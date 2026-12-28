using System.Collections.Concurrent;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Coalesces ChatThread last-message metadata (count, preview, timestamp, sender) in memory and
/// flushes updates periodically to SQLite/MySQL so listing conversations (GET /api/threads) never
/// opens cold ArrayDb partitions or storms the relational database on every message send.
/// </summary>
public sealed class ThreadHeadWriteBehindService(
    IServiceScopeFactory scopeFactory,
    ILogger<ThreadHeadWriteBehindService> logger) : ISingletonDependency, IAsyncDisposable, IDisposable
{
    private const int FlushIntervalMs = 3_000;
    private const int FlushChunkSize = 200;
    private const int MaxOverlayEntries = 16_384;
    private const int MaxPreviewChars = 128;

    private readonly ConcurrentDictionary<int, ThreadHeadInfo> _pending = new();
    private readonly ConcurrentDictionary<int, ThreadHeadInfo> _overlay = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _disposed;

    public void RecordHead(int threadId, ThreadHeadInfo head)
    {
        if (head.TotalCount <= 0 && head.LastMessage == null)
        {
            return;
        }

        var merged = _overlay.AddOrUpdate(
            threadId,
            head,
            (_, existing) => PickNewer(existing, head));
        _pending.AddOrUpdate(
            threadId,
            merged,
            (_, existing) => PickNewer(existing, merged));

        if (_pending.IsEmpty && _overlay.Count > MaxOverlayEntries)
        {
            PruneOverlayLockFree();
        }
    }

    public void ClearForThread(int threadId)
    {
        _pending.TryRemove(threadId, out _);
        _overlay.TryRemove(threadId, out _);
    }

    /// <summary>
    /// Resolves a thread's head metadata strictly without touching ArrayDb disk files.
    /// Returns null only for legacy pre-migration partitions whose SQL metadata has not yet been backfilled.
    /// </summary>
    public ThreadHeadInfo? TryResolveHeadWithoutDisk(ChatThread thread, MessageStorageService messageStorage)
    {
        if (_overlay.TryGetValue(thread.Id, out var overlayHead))
        {
            return overlayHead;
        }

        var cached = messageStorage.TryGetCachedThreadHead(thread.Id);
        if (cached != null)
        {
            return cached;
        }

        if (thread.TotalMessageCount > 0 || thread.LastMessageTime.HasValue)
        {
            return FromSqlMetadata(thread);
        }

        return null;
    }

    /// <summary>
    /// Resolves a thread's head metadata without opening cold ArrayDb partitions whenever SQL metadata exists.
    /// Performs a one-time lazy backfill into SQL for legacy threads whose metadata columns are still empty.
    /// </summary>
    public ThreadHeadInfo ResolveThreadHead(ChatThread thread, MessageStorageService messageStorage)
    {
        var fast = TryResolveHeadWithoutDisk(thread, messageStorage);
        if (fast != null)
        {
            return fast;
        }

        var diskHead = messageStorage.GetThreadHead(thread.Id);
        if (diskHead.TotalCount > 0 || diskHead.LastMessage != null)
        {
            RecordHead(thread.Id, diskHead);
        }

        return diskHead;
    }

    public void StartPeriodicFlush()
    {
        lock (_lifecycleLock)
        {
            if (_disposed != 0 || _loopTask != null)
            {
                return;
            }

            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(token), token);
        }
    }

    public async Task StopAndFlushAsync()
    {
        CancellationTokenSource? cts;
        Task? loopTask;
        lock (_lifecycleLock)
        {
            cts = _loopCts;
            loopTask = _loopTask;
            _loopCts = null;
            _loopTask = null;
        }

        if (cts != null)
        {
            await cts.CancelAsync();
            if (loopTask != null)
            {
                try
                {
                    await loopTask;
                }
                catch (OperationCanceledException)
                {
                    // Expected during host shutdown.
                }
            }

            cts.Dispose();
        }

        await FlushAsync(CancellationToken.None);
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_pending.IsEmpty)
        {
            PruneOverlayIfOversized();
            return;
        }

        await _flushLock.WaitAsync(cancellationToken);
        try
        {
            var drained = new List<KeyValuePair<int, ThreadHeadInfo>>();
            foreach (var key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out var value))
                {
                    drained.Add(new KeyValuePair<int, ThreadHeadInfo>(key, value));
                }
            }

            if (drained.Count == 0)
            {
                PruneOverlayIfOversized();
                return;
            }

            for (var offset = 0; offset < drained.Count; offset += FlushChunkSize)
            {
                var count = Math.Min(FlushChunkSize, drained.Count - offset);
                var chunk = drained.GetRange(offset, count);
                var targets = new Dictionary<int, ThreadHeadInfo>(chunk.Count);
                var threadIds = new List<int>(chunk.Count);

                foreach (var item in chunk)
                {
                    targets[item.Key] = item.Value;
                    threadIds.Add(item.Key);
                }

                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var dbContext = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                    var threads = await dbContext.ChatThreads
                        .Where(t => threadIds.Contains(t.Id))
                        .ToListAsync(cancellationToken);

                    var dirty = false;
                    foreach (var thread in threads)
                    {
                        if (!targets.TryGetValue(thread.Id, out var target))
                        {
                            continue;
                        }

                        var shouldUpdate =
                            target.TotalCount > thread.TotalMessageCount ||
                            (target.TotalCount == thread.TotalMessageCount &&
                             thread.LastMessageTime == null &&
                             target.LastMessage != null);
                        if (!shouldUpdate)
                        {
                            continue;
                        }

                        thread.TotalMessageCount = Math.Max(thread.TotalMessageCount, target.TotalCount);
                        if (target.LastMessage != null)
                        {
                            var preview = target.LastMessage.Preview;
                            thread.LastMessagePreview = preview.Length > MaxPreviewChars ? preview[..MaxPreviewChars] : preview;
                            thread.LastMessageTime = DateTime.SpecifyKind(target.LastMessage.SendTime, DateTimeKind.Utc);
                            thread.LastMessageSenderId = target.LastMessage.SenderId;
                        }

                        dirty = true;
                    }

                    if (dirty)
                    {
                        await dbContext.SaveChangesAsync(cancellationToken);
                    }

                    foreach (var item in chunk)
                    {
                        if (!_pending.ContainsKey(item.Key))
                        {
                            ((ICollection<KeyValuePair<int, ThreadHeadInfo>>)_overlay).Remove(item);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Failed to flush {Count} coalesced ChatThread metadata update(s); re-queueing for retry.", chunk.Count);
                    foreach (var item in chunk)
                    {
                        _pending.AddOrUpdate(
                            item.Key,
                            item.Value,
                            (_, existing) => PickNewer(existing, item.Value));
                    }
                }
            }

            PruneOverlayIfOversized();
        }
        finally
        {
            _flushLock.Release();
        }
    }

    private static ThreadHeadInfo FromSqlMetadata(ChatThread thread)
    {
        var lastMessage = thread.LastMessageTime.HasValue
            ? new MessageHeadSnapshot(
                thread.LastMessagePreview ?? string.Empty,
                DateTime.SpecifyKind(thread.LastMessageTime.Value, DateTimeKind.Utc),
                thread.LastMessageSenderId ?? string.Empty)
            : null;
        return new ThreadHeadInfo(thread.TotalMessageCount, lastMessage);
    }

    private static ThreadHeadInfo PickNewer(ThreadHeadInfo existing, ThreadHeadInfo candidate)
    {
        if (candidate.TotalCount > existing.TotalCount)
        {
            return candidate;
        }

        if (candidate.TotalCount == existing.TotalCount &&
            candidate.LastMessage != null &&
            existing.LastMessage == null)
        {
            return candidate;
        }

        return existing;
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(FlushIntervalMs));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            try
            {
                await FlushAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unexpected error during periodic ChatThread metadata flush.");
            }
        }
    }

    private void PruneOverlayIfOversized()
    {
        if (_overlay.Count > MaxOverlayEntries)
        {
            PruneOverlayLockFree();
        }
    }

    private void PruneOverlayLockFree()
    {
        var removed = 0;
        foreach (var key in _overlay.Keys)
        {
            if (_pending.ContainsKey(key))
            {
                continue;
            }

            if (_overlay.TryRemove(key, out _) && ++removed >= MaxOverlayEntries / 4)
            {
                break;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAndFlushAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to flush ChatThread metadata write-behind buffer during dispose.");
        }

        _flushLock.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

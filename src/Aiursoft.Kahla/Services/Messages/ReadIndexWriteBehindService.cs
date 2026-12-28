using System.Collections.Concurrent;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Coalesces monotonic ReadMessageIndex advances in memory and flushes them in batches to the
/// relational database so hot message sends and reads do not storm SQLite/MySQL or thrash
/// EF Core second-level cache tables.
/// </summary>
public sealed class ReadIndexWriteBehindService(
    IServiceScopeFactory scopeFactory,
    ILogger<ReadIndexWriteBehindService> logger) : ISingletonDependency, IAsyncDisposable, IDisposable
{
    private const int FlushIntervalMs = 2_000;
    private const int FlushChunkSize = 200;
    private const int MaxOverlayEntries = 16_384;

    private readonly ConcurrentDictionary<(string UserId, int ThreadId), int> _pending = new();
    private readonly ConcurrentDictionary<(string UserId, int ThreadId), int> _overlay = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _disposed;

    public int RecordRead(string userId, int threadId, int readIndex)
    {
        if (readIndex <= 0)
        {
            return 0;
        }

        var key = (userId, threadId);
        var overlayValue = _overlay.AddOrUpdate(
            key,
            readIndex,
            (_, existing) => Math.Max(existing, readIndex));
        _pending.AddOrUpdate(
            key,
            overlayValue,
            (_, existing) => Math.Max(existing, overlayValue));

        if (_pending.IsEmpty && _overlay.Count > MaxOverlayEntries)
        {
            PruneOverlayLockedFree();
        }

        return overlayValue;
    }

    public int GetEffectiveReadIndex(string userId, int threadId, int dbReadIndex)
    {
        if (_overlay.TryGetValue((userId, threadId), out var cached) && cached > dbReadIndex)
        {
            return cached;
        }

        return dbReadIndex;
    }

    public void ClearForThread(int threadId)
    {
        foreach (var key in _pending.Keys)
        {
            if (key.ThreadId == threadId)
            {
                _pending.TryRemove(key, out _);
            }
        }

        foreach (var key in _overlay.Keys)
        {
            if (key.ThreadId == threadId)
            {
                _overlay.TryRemove(key, out _);
            }
        }
    }

    public void ClearForUserInThread(string userId, int threadId)
    {
        var key = (userId, threadId);
        _pending.TryRemove(key, out _);
        _overlay.TryRemove(key, out _);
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
            var drained = new List<KeyValuePair<(string UserId, int ThreadId), int>>();
            foreach (var key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out var value))
                {
                    drained.Add(new KeyValuePair<(string UserId, int ThreadId), int>(key, value));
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
                var targets = new Dictionary<(string UserId, int ThreadId), int>(chunk.Count);
                var userIds = new HashSet<string>(StringComparer.Ordinal);
                var threadIds = new HashSet<int>();

                foreach (var item in chunk)
                {
                    targets[item.Key] = item.Value;
                    userIds.Add(item.Key.UserId);
                    threadIds.Add(item.Key.ThreadId);
                }

                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var dbContext = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                    var relations = await dbContext.UserThreadRelations
                        .Where(r => threadIds.Contains(r.ThreadId) && userIds.Contains(r.UserId))
                        .ToListAsync(cancellationToken);

                    var dirty = false;
                    foreach (var relation in relations)
                    {
                        var key = (relation.UserId, relation.ThreadId);
                        if (targets.TryGetValue(key, out var targetIndex) && targetIndex > relation.ReadMessageIndex)
                        {
                            relation.ReadMessageIndex = targetIndex;
                            dirty = true;
                        }
                    }

                    if (dirty)
                    {
                        await dbContext.SaveChangesAsync(cancellationToken);
                    }

                    foreach (var item in chunk)
                    {
                        if (!_pending.ContainsKey(item.Key))
                        {
                            ((ICollection<KeyValuePair<(string UserId, int ThreadId), int>>)_overlay)
                                .Remove(item);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Failed to flush {Count} coalesced ReadMessageIndex update(s); re-queueing for retry.", chunk.Count);
                    foreach (var item in chunk)
                    {
                        _pending.AddOrUpdate(
                            item.Key,
                            item.Value,
                            (_, existing) => Math.Max(existing, item.Value));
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
                logger.LogWarning(ex, "Unexpected error during periodic ReadMessageIndex flush.");
            }
        }
    }

    private void PruneOverlayIfOversized()
    {
        if (_overlay.Count > MaxOverlayEntries)
        {
            PruneOverlayLockedFree();
        }
    }

    private void PruneOverlayLockedFree()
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
            logger.LogWarning(ex, "Failed to flush ReadMessageIndex write-behind buffer during dispose.");
        }

        _flushLock.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

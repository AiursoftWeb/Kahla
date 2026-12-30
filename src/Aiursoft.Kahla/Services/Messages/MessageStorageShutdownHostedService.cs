using Aiursoft.Kahla.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Periodically fsyncs dirty ArrayDb partitions (bounding hard-crash loss to seconds),
/// reconciles SQL thread metadata against actual ArrayDb counts on startup after crashes,
/// and flushes all write buffers cleanly before host shutdown.
/// </summary>
public class MessageStorageShutdownHostedService(
    MessageStorageService messageStorage,
    ReadIndexWriteBehindService readIndexWriteBehind,
    ThreadHeadWriteBehindService threadHeadWriteBehind,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<MessageStorageShutdownHostedService> logger) : IHostedService
{
    private static readonly TimeSpan PeriodicSyncInterval = TimeSpan.FromSeconds(5);
    private CancellationTokenSource? _syncLoopCts;
    private Task? _syncLoopTask;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await ReconcileSqlWithArrayDbAsync(cancellationToken);

        readIndexWriteBehind.StartPeriodicFlush();
        threadHeadWriteBehind.StartPeriodicFlush();

        _syncLoopCts = new CancellationTokenSource();
        var loopToken = _syncLoopCts.Token;
        _syncLoopTask = Task.Run(() => RunPeriodicSyncLoopAsync(loopToken), loopToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_syncLoopCts != null)
        {
            await _syncLoopCts.CancelAsync();
            if (_syncLoopTask != null)
            {
                try
                {
                    await _syncLoopTask;
                }
                catch (OperationCanceledException)
                {
                    // Expected during host shutdown.
                }
            }

            _syncLoopCts.Dispose();
            _syncLoopCts = null;
            _syncLoopTask = null;
        }

        logger.LogInformation("Flushing coalesced ReadMessageIndex updates before shutdown...");
        try
        {
            await readIndexWriteBehind.StopAndFlushAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to flush ReadMessageIndex updates during shutdown.");
        }

        logger.LogInformation("Flushing coalesced ChatThread metadata updates before shutdown...");
        try
        {
            await threadHeadWriteBehind.StopAndFlushAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to flush ChatThread metadata updates during shutdown.");
        }

        logger.LogInformation("Flushing ArrayDb message partitions before shutdown...");
        await messageStorage.SyncAsync();
        await messageStorage.DisposeAsync();
    }

    private async Task RunPeriodicSyncLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PeriodicSyncInterval);
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            if (!messageStorage.HasDirtyWrites)
            {
                continue;
            }

            try
            {
                await messageStorage.SyncAsync();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Periodic ArrayDb SyncAsync failed; will retry on next interval.");
            }
        }
    }

    /// <summary>
    /// Detects and repairs SQL vs ArrayDb count drift caused by an unclean shutdown (OOM/SIGKILL),
    /// ensuring SQL TotalMessageCount and UserThreadRelation.ReadMessageIndex never remain permanently
    /// ahead of the actual persisted ArrayDb partition count.
    /// </summary>
    private async Task ReconcileSqlWithArrayDbAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = serviceScopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            if (!await dbContext.CanConnectAsync())
            {
                return;
            }

            var existingPartitionIds = messageStorage.GetExistingPartitionIds();
            var trackedThreads = await dbContext.ChatThreads
                .Where(t => t.TotalMessageCount > 0 || existingPartitionIds.Contains(t.Id))
                .ToListAsync(cancellationToken);
            if (trackedThreads.Count == 0)
            {
                return;
            }

            var loweredThreadIds = new List<(int ThreadId, int ActualCount)>();
            var anyUpdated = false;
            foreach (var thread in trackedThreads)
            {
                var diskHead = messageStorage.GetThreadHead(thread.Id);
                if (diskHead.TotalCount != thread.TotalMessageCount)
                {
                    logger.LogWarning(
                        "Reconciling thread {ThreadId}: SQL TotalMessageCount={SqlCount} differed from ArrayDb count={DiskCount} after unclean shutdown.",
                        thread.Id,
                        thread.TotalMessageCount,
                        diskHead.TotalCount);
                    var wasLowered = diskHead.TotalCount < thread.TotalMessageCount;
                    thread.TotalMessageCount = diskHead.TotalCount;
                    if (diskHead.LastMessage != null)
                    {
                        var preview = diskHead.LastMessage.Preview;
                        thread.LastMessagePreview = preview.Length > 128 ? preview[..128] : preview;
                        thread.LastMessageTime = DateTime.SpecifyKind(diskHead.LastMessage.SendTime, DateTimeKind.Utc);
                        thread.LastMessageSenderId = diskHead.LastMessage.SenderId;
                    }
                    else
                    {
                        thread.LastMessagePreview = null;
                        thread.LastMessageTime = null;
                        thread.LastMessageSenderId = null;
                    }

                    anyUpdated = true;
                    if (wasLowered)
                    {
                        loweredThreadIds.Add((thread.Id, diskHead.TotalCount));
                    }
                }
            }

            if (!anyUpdated)
            {
                return;
            }

            if (loweredThreadIds.Count > 0)
            {
                var idsToClamp = loweredThreadIds.Select(x => x.ThreadId).ToList();
                var countByThread = loweredThreadIds.ToDictionary(x => x.ThreadId, x => x.ActualCount);
                var relations = await dbContext.UserThreadRelations
                    .Where(r => idsToClamp.Contains(r.ThreadId))
                    .ToListAsync(cancellationToken);
                foreach (var rel in relations)
                {
                    var actualCount = countByThread[rel.ThreadId];
                    if (rel.ReadMessageIndex > actualCount)
                    {
                        rel.ReadMessageIndex = actualCount;
                    }
                }
            }

            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Startup SQL-to-ArrayDb reconciliation skipped or encountered a non-fatal error.");
        }
    }
}

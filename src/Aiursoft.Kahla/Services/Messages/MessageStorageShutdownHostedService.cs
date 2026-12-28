namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Flushes all ArrayDb write buffers and closes file handles cleanly before host shutdown.
/// </summary>
public class MessageStorageShutdownHostedService(
    MessageStorageService messageStorage,
    ReadIndexWriteBehindService readIndexWriteBehind,
    ThreadHeadWriteBehindService threadHeadWriteBehind,
    ILogger<MessageStorageShutdownHostedService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        readIndexWriteBehind.StartPeriodicFlush();
        threadHeadWriteBehind.StartPeriodicFlush();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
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
}

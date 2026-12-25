namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Flushes all ArrayDb write buffers and closes file handles cleanly before host shutdown.
/// </summary>
public class MessageStorageShutdownHostedService(
    MessageStorageService messageStorage,
    ILogger<MessageStorageShutdownHostedService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Flushing ArrayDb message partitions before shutdown...");
        await messageStorage.SyncAsync();
        await messageStorage.DisposeAsync();
    }
}

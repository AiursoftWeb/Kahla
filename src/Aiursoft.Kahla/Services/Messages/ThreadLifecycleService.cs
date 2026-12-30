using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Centralizes post-commit runtime state invalidation and storage cleanup when thread membership
/// changes or a thread is dissolved, so no controller can forget a cache, write-behind buffer,
/// realtime channel, ArrayDb partition, or attachment directory.
/// </summary>
public class ThreadLifecycleService(
    ThreadMemberCacheService memberCache,
    ReadIndexWriteBehindService readIndexBuffer,
    ThreadHeadWriteBehindService threadHeadBuffer,
    KahlaRealtimeHub realtimeHub,
    MessageStorageService messageStorage,
    ChatStorageCleanupService chatStorageCleanup) : IScopedDependency
{
    public void OnMemberRemoved(string userId, int threadId)
    {
        memberCache.Invalidate(threadId);
        readIndexBuffer.ClearForUserInThread(userId, threadId);
        realtimeHub.DetachUserFromThread(userId, threadId);
    }

    public async Task OnThreadDissolvedAsync(
        int threadId,
        IReadOnlyList<string>? memberUserIds = null,
        bool preserveStorageForLegalHold = false)
    {
        if (memberUserIds is { Count: > 0 })
        {
            await realtimeHub.BroadcastThreadDissolvedAsync(threadId, memberUserIds);
        }

        memberCache.Invalidate(threadId);
        readIndexBuffer.ClearForThread(threadId);
        threadHeadBuffer.ClearForThread(threadId);
        realtimeHub.RemoveThreadChannel(threadId);
        if (!preserveStorageForLegalHold)
        {
            await messageStorage.DeleteThreadPartitionAsync(threadId);
            chatStorageCleanup.DeleteThreadStorageDirectories(threadId);
        }
    }
}

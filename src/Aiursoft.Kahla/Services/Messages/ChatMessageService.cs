using System.Collections.Concurrent;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

public sealed record SendMessagesResult(
    Code Code,
    string Message,
    int StartOffset,
    int TotalCount,
    List<ChatMessageCommit> Messages,
    List<ChatMessageCommit> DeduplicatedMessages,
    int NewlyAppendedCount)
{
    public SendMessagesResult(
        Code code,
        string message,
        int startOffset,
        int totalCount,
        List<ChatMessageCommit> messages)
        : this(code, message, startOffset, totalCount, messages, [], 0)
    {
    }
}

public sealed record ReadMessagesResult(
    Code Code,
    string Message,
    int StartOffset,
    int TotalCount,
    List<ChatMessageCommit> Messages);

public sealed record MarkReadResult(
    Code Code,
    string Message,
    int ReadMessageIndex,
    int TotalCount,
    int UnreadCount);

public class ChatMessageService(
    TemplateDbContext dbContext,
    MessageStorageService messageStorage,
    ThreadMemberCacheService memberCache,
    ReadIndexWriteBehindService readIndexBuffer,
    ThreadHeadWriteBehindService threadHeadBuffer,
    PushDeviceRegistryService pushDeviceRegistry,
    KahlaRealtimeHub realtimeHub,
    StorageService storageService,
    IServiceScopeFactory scopeFactory,
    ILogger<ChatMessageService> logger) : IScopedDependency
{
    public const int DefaultPageSize = 50;
    public const int MaxBatchCommits = 50;

    public async Task<(Code Code, string Message)> VerifyMembershipAsync(
        string currentUserId,
        int threadId,
        CancellationToken cancellationToken = default)
    {
        var threadExists = await dbContext.ChatThreads
            .AsNoTracking()
            .AnyAsync(t => t.Id == threadId, cancellationToken);
        if (!threadExists)
        {
            return (Code.NotFound, "Thread not found.");
        }

        var isMember = await dbContext.UserThreadRelations
            .AsNoTracking()
            .AnyAsync(r => r.ThreadId == threadId && r.UserId == currentUserId, cancellationToken);
        if (!isMember)
        {
            return (Code.Unauthorized, "You are not a member of this thread.");
        }

        return (Code.JobDone, "Authorized.");
    }

    public async Task<ReadMessagesResult> GetMessagesAsync(
        string currentUserId,
        int threadId,
        int start,
        int take,
        HttpContext httpContext,
        CancellationToken cancellationToken = default,
        bool skipMembershipCheck = false)
    {
        if (!skipMembershipCheck)
        {
            var (authCode, authMessage) = await VerifyMembershipAsync(currentUserId, threadId, cancellationToken);
            if (authCode != Code.JobDone)
            {
                return new ReadMessagesResult(authCode, authMessage, 0, 0, []);
            }
        }

        var normalizedTake = take <= 0 ? DefaultPageSize : Math.Min(take, MessageStorageService.MaxReadTake);
        var (startOffset, totalCount, entities) = messageStorage.ReadRange(threadId, Math.Max(0, start), normalizedTake);
        var commits = await MapEntitiesToCommitsAsync(threadId, startOffset, entities, httpContext, cancellationToken);
        return new ReadMessagesResult(Code.ResultShown, "Messages retrieved.", startOffset, totalCount, commits);
    }

    public async Task<ReadMessagesResult> GetTailMessagesAsync(
        string currentUserId,
        int threadId,
        int take,
        HttpContext httpContext,
        CancellationToken cancellationToken = default,
        bool skipMembershipCheck = false)
    {
        if (!skipMembershipCheck)
        {
            var (authCode, authMessage) = await VerifyMembershipAsync(currentUserId, threadId, cancellationToken);
            if (authCode != Code.JobDone)
            {
                return new ReadMessagesResult(authCode, authMessage, 0, 0, []);
            }
        }

        var normalizedTake = take <= 0 ? DefaultPageSize : Math.Min(take, MessageStorageService.MaxReadTake);
        var (startOffset, totalCount, entities) = messageStorage.ReadTail(threadId, normalizedTake);
        var commits = await MapEntitiesToCommitsAsync(threadId, startOffset, entities, httpContext, cancellationToken);
        return new ReadMessagesResult(Code.ResultShown, "Latest messages retrieved.", startOffset, totalCount, commits);
    }

    public async Task<SendMessagesResult> SendMessagesAsync(
        string currentUserId,
        int threadId,
        IReadOnlyList<PushMessageCommitInput>? inputs,
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        if (inputs == null || inputs.Count == 0)
        {
            return new SendMessagesResult(Code.InvalidInput, "At least one message commit is required.", 0, 0, []);
        }

        if (inputs.Count > MaxBatchCommits)
        {
            return new SendMessagesResult(Code.InvalidInput, $"Cannot send more than {MaxBatchCommits} messages in a single batch.", 0, 0, []);
        }

        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == threadId, cancellationToken);
        if (thread == null)
        {
            return new SendMessagesResult(Code.NotFound, "Thread not found.", 0, 0, []);
        }

        var myRelation = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId, cancellationToken);
        if (myRelation == null)
        {
            return new SendMessagesResult(Code.Unauthorized, "You are not a member of this thread.", 0, 0, []);
        }

        if (myRelation.Banned)
        {
            return new SendMessagesResult(Code.Unauthorized, "You are muted in this thread.", 0, 0, []);
        }

        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == currentUserId;
        if (!thread.AllowMembersSendMessages && !isAdminOrOwner)
        {
            return new SendMessagesResult(Code.Unauthorized, "Only thread administrators can send messages in this thread.", 0, 0, []);
        }

        var memberRelations = await memberCache.GetMembersAsync(threadId, dbContext, cancellationToken);
        var memberUserIds = memberRelations.Select(r => r.UserId).ToList();

        if (thread.IsDirectMessage)
        {
            var peerId = memberUserIds.FirstOrDefault(id => id != currentUserId);
            if (peerId != null)
            {
                var isBlocked = await dbContext.BlockRecords.AnyAsync(b =>
                    (b.CreatorId == currentUserId && b.TargetId == peerId) ||
                    (b.CreatorId == peerId && b.TargetId == currentUserId), cancellationToken);
                if (isBlocked)
                {
                    return new SendMessagesResult(Code.Unauthorized, "Cannot send messages to a blocked user.", 0, 0, []);
                }
            }
        }

        var senderBytes = MessageInDatabaseEntity.EncodeSenderId(currentUserId);
        var entities = new MessageInDatabaseEntity[inputs.Count];
        var nowUtc = DateTime.UtcNow;

        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            if (string.IsNullOrEmpty(input.Content) || input.Content.Length > MessageInDatabaseEntity.ContentMaxChars)
            {
                return new SendMessagesResult(
                    Code.InvalidInput,
                    $"Message content must be between 1 and {MessageInDatabaseEntity.ContentMaxChars} characters.",
                    0,
                    0,
                    []);
            }

            Guid messageId;
            if (string.IsNullOrWhiteSpace(input.Id))
            {
                messageId = Guid.NewGuid();
            }
            else if (!Guid.TryParse(input.Id.Trim(), out messageId))
            {
                return new SendMessagesResult(Code.InvalidInput, "Message commit Id must be a valid GUID.", 0, 0, []);
            }

            List<string>? normalizedAts = null;
            if (input.Ats is { Count: > 0 })
            {
                if (input.Ats.Count > MessageInDatabaseEntity.MaxAtsCount)
                {
                    return new SendMessagesResult(
                        Code.InvalidInput,
                        $"A message cannot mention more than {MessageInDatabaseEntity.MaxAtsCount} users.",
                        0,
                        0,
                        []);
                }

                normalizedAts = new List<string>(input.Ats.Count);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var rawAt in input.Ats)
                {
                    if (string.IsNullOrWhiteSpace(rawAt))
                    {
                        continue;
                    }

                    var trimmedAt = rawAt.Trim();

                    if (trimmedAt.Length > MessageInDatabaseEntity.AtUserIdMaxChars ||
                        trimmedAt.Any(char.IsControl))
                    {
                        return new SendMessagesResult(Code.InvalidInput, "Invalid user ID in Ats list.", 0, 0, []);
                    }

                    if (seen.Add(trimmedAt))
                    {
                        normalizedAts.Add(trimmedAt);
                    }
                }
            }

            var previewSource = string.IsNullOrWhiteSpace(input.Preview) ? input.Content : input.Preview;
            entities[i] = new MessageInDatabaseEntity
            {
                PartitionId = threadId,
                MessageId = messageId,
                SenderIdBytes = senderBytes,
                SendTime = nowUtc,
                Flags = input.Flags,
                PreviewBytes = MessageInDatabaseEntity.EncodePreview(previewSource),
                Content = input.Content,
                AtsStored = MessageInDatabaseEntity.EncodeAts(normalizedAts)
            };
        }

        // Persist atomically under per-thread SemaphoreSlim with O(1) bounded MessageId idempotency deduplication;
        // lock is released before broadcasting over network.
        var appendResult = await messageStorage.AppendIdempotentAsync(threadId, currentUserId, entities, cancellationToken);

        var effectiveRead = readIndexBuffer.GetEffectiveReadIndex(currentUserId, threadId, myRelation.ReadMessageIndex);
        if (appendResult.TotalCount > effectiveRead)
        {
            readIndexBuffer.RecordRead(currentUserId, threadId, appendResult.TotalCount);
        }

        var sender = myRelation.User;
        var senderAvatarUrl = $"{storageService.RelativePathToInternetUrl(sender.AvatarRelativePath, httpContext)}?w=128&square=true";
        var allCommits = new List<ChatMessageCommit>(appendResult.Outcomes.Count);
        var newlyAppendedCommits = new List<ChatMessageCommit>(appendResult.NewlyAppendedCount);
        var deduplicatedCommits = new List<ChatMessageCommit>(appendResult.DeduplicatedCount);
        var newMentionedUserIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var outcome in appendResult.Outcomes)
        {
            var e = outcome.Entity;
            var ats = e.GetAts();
            var commit = new ChatMessageCommit
            {
                Id = e.MessageId.ToString("D"),
                Offset = outcome.Offset,
                ThreadId = threadId,
                SenderId = currentUserId,
                SenderDisplayName = sender.DisplayName,
                SenderAvatarUrl = senderAvatarUrl,
                Content = e.Content,
                Preview = e.GetPreview(),
                Ats = ats,
                Flags = e.Flags,
                SendTime = e.GetSendTimeUtc()
            };
            allCommits.Add(commit);
            if (outcome.WasDeduplicated)
            {
                deduplicatedCommits.Add(commit);
            }
            else
            {
                newlyAppendedCommits.Add(commit);
                foreach (var atUserId in ats)
                {
                    newMentionedUserIds.Add(atUserId);
                }
            }
        }

        if (newlyAppendedCommits.Count > 0)
        {
            var lastCommit = newlyAppendedCommits[^1];
            threadHeadBuffer.RecordHead(
                threadId,
                new ThreadHeadInfo(
                    appendResult.TotalCount,
                    new MessageHeadSnapshot(lastCommit.Preview, lastCommit.SendTime, currentUserId)));

            await realtimeHub.BroadcastNewMessagesAsync(
                threadId,
                memberUserIds,
                newlyAppendedCommits[0].Offset,
                appendResult.TotalCount,
                newlyAppendedCommits,
                newMentionedUserIds);

            await pushDeviceRegistry.EnsureInitializedAsync(dbContext, cancellationToken);
            var offlineRecipientIds = memberRelations
                .Where(r =>
                    r.UserId != currentUserId &&
                    !r.Muted &&
                    pushDeviceRegistry.UserMayHaveDevices(r.UserId) &&
                    !realtimeHub.IsUserOnline(r.UserId))
                .Select(r => r.UserId)
                .ToList();
            if (offlineRecipientIds.Count > 0)
            {
                var pushTitle = thread.IsDirectMessage ? sender.DisplayName : thread.Name;
                var pushPreview = newlyAppendedCommits[^1].Preview;
                var pushBody = thread.IsDirectMessage
                    ? pushPreview
                    : $"{sender.DisplayName}: {pushPreview}";
                DispatchOfflinePush(offlineRecipientIds, threadId, pushTitle, pushBody);
            }
        }

        return new SendMessagesResult(
            Code.JobDone,
            "Messages sent.",
            appendResult.StartOffset,
            appendResult.TotalCount,
            allCommits,
            deduplicatedCommits,
            newlyAppendedCommits.Count);
    }

    private void DispatchOfflinePush(
        List<string> offlineRecipientIds,
        int threadId,
        string title,
        string body)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            title,
            body,
            threadId
        });

        _ = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var scopedDb = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                var vapid = scope.ServiceProvider.GetRequiredService<VapidKeyService>();
                var pushSender = scope.ServiceProvider.GetRequiredService<WebPushSenderService>();

                var devices = new List<Device>();
                foreach (var chunk in offlineRecipientIds.Chunk(200))
                {
                    var batch = await scopedDb.Devices
                        .Where(d => chunk.Contains(d.OwnerId))
                        .ToListAsync(cts.Token);
                    devices.AddRange(batch);
                }

                if (devices.Count == 0)
                {
                    return;
                }

                var (pub, priv) = await vapid.GetKeyPairAsync();
                var dead = new ConcurrentBag<Device>();
                await Parallel.ForEachAsync(
                    devices,
                    new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cts.Token },
                    async (device, token) =>
                    {
                        var outcome = await pushSender.SendAsync(device, payload, pub, priv, token);
                        if (outcome == WebPushSendOutcome.Gone)
                        {
                            dead.Add(device);
                        }
                    });

                if (!dead.IsEmpty)
                {
                    var affectedOwners = dead.Select(d => d.OwnerId).Distinct(StringComparer.Ordinal).ToList();
                    scopedDb.Devices.RemoveRange(dead);
                    await scopedDb.SaveChangesAsync(cts.Token);
                    foreach (var ownerId in affectedOwners)
                    {
                        await pushDeviceRegistry.RefreshUserAsync(ownerId, scopedDb, cts.Token);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Offline Web Push dispatch failed for thread {ThreadId}.", threadId);
            }
        });
    }

    public async Task<MarkReadResult> MarkReadAsync(
        string currentUserId,
        int threadId,
        int? readMessageIndex,
        CancellationToken cancellationToken = default)
    {
        var relation = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == threadId && r.UserId == currentUserId)
            .Select(r => new { r.ReadMessageIndex })
            .FirstOrDefaultAsync(cancellationToken);
        if (relation == null)
        {
            return new MarkReadResult(Code.NotFound, "You are not a member of this thread.", 0, 0, 0);
        }

        var totalCount = messageStorage.GetCount(threadId);
        var effectiveCurrent = readIndexBuffer.GetEffectiveReadIndex(currentUserId, threadId, relation.ReadMessageIndex);
        var requested = readMessageIndex ?? totalCount;
        var clampedTarget = Math.Clamp(requested, 0, totalCount);
        if (clampedTarget > effectiveCurrent)
        {
            effectiveCurrent = readIndexBuffer.RecordRead(currentUserId, threadId, clampedTarget);
        }

        var unread = Math.Max(0, totalCount - effectiveCurrent);
        return new MarkReadResult(Code.JobDone, "Read position updated.", effectiveCurrent, totalCount, unread);
    }

    private async Task<List<ChatMessageCommit>> MapEntitiesToCommitsAsync(
        int threadId,
        int startOffset,
        MessageInDatabaseEntity[] entities,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (entities.Length == 0)
        {
            return [];
        }

        var senderIds = new HashSet<string>(StringComparer.Ordinal);
        var decodedSenderIds = new string[entities.Length];
        for (var i = 0; i < entities.Length; i++)
        {
            var id = entities[i].GetSenderId();
            decodedSenderIds[i] = id;
            if (!string.IsNullOrEmpty(id))
            {
                senderIds.Add(id);
            }
        }

        var users = senderIds.Count == 0
            ? new Dictionary<string, (string DisplayName, string AvatarRelativePath)>()
            : await dbContext.Users
                .AsNoTracking()
                .Where(u => senderIds.Contains(u.Id))
                .ToDictionaryAsync(
                    u => u.Id,
                    u => (u.DisplayName, u.AvatarRelativePath),
                    cancellationToken);

        var defaultAvatarUrl = $"{storageService.RelativePathToInternetUrl(User.DefaultAvatarPath, httpContext)}?w=128&square=true";
        var avatarUrlCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<ChatMessageCommit>(entities.Length);

        for (var i = 0; i < entities.Length; i++)
        {
            var e = entities[i];
            var senderId = decodedSenderIds[i];
            string displayName;
            string avatarUrl;

            if (users.TryGetValue(senderId, out var userInfo))
            {
                displayName = userInfo.DisplayName;
                if (!avatarUrlCache.TryGetValue(userInfo.AvatarRelativePath, out avatarUrl!))
                {
                    avatarUrl = $"{storageService.RelativePathToInternetUrl(userInfo.AvatarRelativePath, httpContext)}?w=128&square=true";
                    avatarUrlCache[userInfo.AvatarRelativePath] = avatarUrl;
                }
            }
            else
            {
                displayName = "Deleted User";
                avatarUrl = defaultAvatarUrl;
            }

            result.Add(new ChatMessageCommit
            {
                Id = e.MessageId.ToString("D"),
                Offset = startOffset + i,
                ThreadId = threadId,
                SenderId = senderId,
                SenderDisplayName = displayName,
                SenderAvatarUrl = avatarUrl,
                Content = e.Content,
                Preview = e.GetPreview(),
                Ats = e.GetAts(),
                Flags = e.Flags,
                SendTime = e.GetSendTimeUtc()
            });
        }

        return result;
    }
}

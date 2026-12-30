using System.Collections.Concurrent;
using System.Text.Json;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Moderation;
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
    UserDisplayCacheService userDisplayCache,
    UserBanCacheService banCache,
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
        var snapshot = await memberCache.GetAccessSnapshotAsync(threadId, dbContext, cancellationToken);
        if (snapshot == null)
        {
            return (Code.NotFound, "Thread not found.");
        }

        if (!snapshot.MembersByUserId.ContainsKey(currentUserId))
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

        if (await banCache.IsUserBannedOrMissingAsync(currentUserId, dbContext, cancellationToken))
        {
            return new SendMessagesResult(Code.Unauthorized, "Your account has been suspended.", 0, 0, []);
        }

        var snapshot = await memberCache.GetAccessSnapshotAsync(threadId, dbContext, cancellationToken);
        if (snapshot == null)
        {
            return new SendMessagesResult(Code.NotFound, "Thread not found.", 0, 0, []);
        }

        if (!snapshot.MembersByUserId.TryGetValue(currentUserId, out var myMember))
        {
            return new SendMessagesResult(Code.Unauthorized, "You are not a member of this thread.", 0, 0, []);
        }

        if (myMember.Banned)
        {
            return new SendMessagesResult(Code.Unauthorized, "You are muted in this thread.", 0, 0, []);
        }

        var isAdminOrOwner = myMember.Role == UserThreadRole.Admin || snapshot.OwnerUserId == currentUserId;
        if (!snapshot.AllowMembersSendMessages && !isAdminOrOwner)
        {
            return new SendMessagesResult(Code.Unauthorized, "Only thread administrators can send messages in this thread.", 0, 0, []);
        }

        if (snapshot.IsDirectMessage && snapshot.HasDirectMessageBlock)
        {
            return new SendMessagesResult(Code.Unauthorized, "Cannot send messages to a blocked user.", 0, 0, []);
        }

        var memberRelations = snapshot.Members;
        var memberUserIds = snapshot.MemberUserIds;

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

            var previewSource = DeriveTrustedPreview(input.Content, input.Preview);
            entities[i] = new MessageInDatabaseEntity
            {
                PartitionId = threadId,
                MessageId = messageId,
                SenderIdBytes = senderBytes,
                SendTime = nowUtc,
                Flags = input.Flags & 0x00FF,
                PreviewBytes = MessageInDatabaseEntity.EncodePreview(previewSource),
                Content = input.Content,
                AtsStored = MessageInDatabaseEntity.EncodeAts(normalizedAts)
            };
        }

        // Persist atomically under per-thread SemaphoreSlim with O(1) bounded MessageId idempotency deduplication;
        // lock is released before broadcasting over network.
        var appendResult = await messageStorage.AppendIdempotentAsync(threadId, currentUserId, entities, cancellationToken);

        var effectiveRead = readIndexBuffer.GetEffectiveReadIndex(currentUserId, threadId, myMember.InitialReadMessageIndex);
        if (appendResult.TotalCount > effectiveRead)
        {
            readIndexBuffer.RecordRead(currentUserId, threadId, appendResult.TotalCount);
        }

        var resolvedSender = await userDisplayCache.GetUserAsync(currentUserId, dbContext, cancellationToken);
        var senderDeleted = resolvedSender == null;
        var senderInfo = resolvedSender ?? new UserDisplayEntry("Deleted User", User.DefaultAvatarPath);
        var senderAvatarUrl = $"{storageService.RelativePathToInternetUrl(senderInfo.AvatarRelativePath, httpContext)}?w=128&square=true";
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
                SenderDisplayName = senderInfo.DisplayName,
                SenderAvatarUrl = senderAvatarUrl,
                SenderDeleted = senderDeleted,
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
                var pushTitle = snapshot.IsDirectMessage ? senderInfo.DisplayName : snapshot.Name;
                var pushPreview = newlyAppendedCommits[^1].Preview;
                var pushBody = snapshot.IsDirectMessage
                    ? pushPreview
                    : $"{senderInfo.DisplayName}: {pushPreview}";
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
        var payload = JsonSerializer.Serialize(new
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
        var snapshot = await memberCache.GetAccessSnapshotAsync(threadId, dbContext, cancellationToken);
        if (snapshot == null || !snapshot.MembersByUserId.TryGetValue(currentUserId, out var myMember))
        {
            return new MarkReadResult(Code.NotFound, "You are not a member of this thread.", 0, 0, 0);
        }

        var totalCount = messageStorage.GetCount(threadId);
        var effectiveCurrent = readIndexBuffer.GetEffectiveReadIndex(currentUserId, threadId, myMember.InitialReadMessageIndex);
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
            ? new Dictionary<string, UserDisplayEntry>(StringComparer.Ordinal)
            : await userDisplayCache.GetUsersAsync(senderIds, dbContext, cancellationToken);

        var defaultAvatarUrl = $"{storageService.RelativePathToInternetUrl(User.DefaultAvatarPath, httpContext)}?w=128&square=true";
        var avatarUrlCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<ChatMessageCommit>(entities.Length);

        for (var i = 0; i < entities.Length; i++)
        {
            var e = entities[i];
            var senderId = decodedSenderIds[i];
            string displayName;
            string avatarUrl;
            bool isSenderDeleted;

            if (users.TryGetValue(senderId, out var userInfo))
            {
                isSenderDeleted = false;
                displayName = userInfo.DisplayName;
                if (!avatarUrlCache.TryGetValue(userInfo.AvatarRelativePath, out avatarUrl!))
                {
                    avatarUrl = $"{storageService.RelativePathToInternetUrl(userInfo.AvatarRelativePath, httpContext)}?w=128&square=true";
                    avatarUrlCache[userInfo.AvatarRelativePath] = avatarUrl;
                }
            }
            else
            {
                isSenderDeleted = true;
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
                SenderDeleted = isSenderDeleted,
                Content = e.Content,
                Preview = e.GetPreview(),
                Ats = e.GetAts(),
                Flags = e.Flags,
                SendTime = e.GetSendTimeUtc()
            });
        }

        return result;
    }

    /// <summary>
    /// Derives a trustworthy message preview directly from the message body when content is a v2 JSON envelope,
    /// preventing senders from spoofing WebPush or conversation list previews with misleading phishing text.
    /// </summary>
    private static string DeriveTrustedPreview(string content, string? fallbackPreview)
    {
        var trimmed = content.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("segments", out var segments) &&
                    segments.ValueKind == JsonValueKind.Array &&
                    segments.GetArrayLength() > 0)
                {
                    var parts = new List<string>(2);
                    foreach (var seg in segments.EnumerateArray())
                    {
                        if (seg.ValueKind != JsonValueKind.Object ||
                            !seg.TryGetProperty("type", out var typeProp) ||
                            typeProp.ValueKind != JsonValueKind.String)
                        {
                            continue;
                        }

                        var segType = typeProp.GetString();
                        switch (segType)
                        {
                            case "text":
                                if (seg.TryGetProperty("content", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                                {
                                    var text = textProp.GetString()?.Trim();
                                    if (!string.IsNullOrEmpty(text))
                                    {
                                        parts.Add(text);
                                    }
                                }
                                break;
                            case "image":
                                parts.Add("[Image]");
                                break;
                            case "voice":
                                parts.Add("[Voice]");
                                break;
                            case "video":
                                parts.Add("[Video]");
                                break;
                            case "file":
                                if (seg.TryGetProperty("content", out var fileObj) &&
                                    fileObj.ValueKind == JsonValueKind.Object &&
                                    fileObj.TryGetProperty("fileName", out var fn) &&
                                    fn.ValueKind == JsonValueKind.String &&
                                    !string.IsNullOrWhiteSpace(fn.GetString()))
                                {
                                    parts.Add($"[File: {fn.GetString()!.Trim()}]");
                                }
                                else
                                {
                                    parts.Add("[File]");
                                }
                                break;
                            case "contact-card":
                                parts.Add("[Contact]");
                                break;
                            case "thread-invitation":
                                parts.Add("[Group Invitation]");
                                break;
                        }

                        if (parts.Count >= 3)
                        {
                            break;
                        }
                    }

                    if (parts.Count > 0)
                    {
                        return string.Join(' ', parts);
                    }
                }
            }
            catch (JsonException)
            {
                // Non-JSON plain text falls through below.
            }
        }

        return string.IsNullOrWhiteSpace(trimmed) ? (fallbackPreview ?? string.Empty) : trimmed;
    }
}

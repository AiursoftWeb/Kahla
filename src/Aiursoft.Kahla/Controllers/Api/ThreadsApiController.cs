using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

/// <summary>
/// Thread listing, direct/group creation, thread details, settings, personal state, and dissolution.
/// Member governance lives in <see cref="ThreadMembersApiController"/>; soft invites live in
/// <see cref="ThreadInvitesApiController"/>.
/// </summary>
[Authorize]
[LimitPerMin(180)]
[Route("api/threads")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class ThreadsApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    KahlaApiMapper mapper,
    StorageService storageService,
    MessageStorageService messageStorage,
    ThreadMemberCacheService memberCache,
    UserDisplayCacheService userDisplayCache,
    ReadIndexWriteBehindService readIndexBuffer,
    ThreadHeadWriteBehindService threadHeadBuffer,
    ThreadReadService threadReadService,
    ThreadLifecycleService threadLifecycle,
    KahlaRealtimeHub realtimeHub,
    GlobalSettingsService globalSettingsService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Mine()
    {
        var currentUserId = userManager.GetUserId(User)!;
        var relations = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.UserId == currentUserId)
            .Include(r => r.Thread)
            .OrderByDescending(r => r.Pinned)
            .ThenByDescending(r => r.Thread.LastMessageTime ?? r.Thread.CreateTime)
            .ToListAsync();

        var threadIds = relations.Select(r => r.ThreadId).ToList();
        var memberCounts = new Dictionary<int, int>(threadIds.Count);
        List<int>? coldCountThreadIds = null;
        foreach (var tid in threadIds)
        {
            var cachedSnap = memberCache.TryGetCachedSnapshot(tid);
            if (cachedSnap != null)
            {
                memberCounts[tid] = cachedSnap.Members.Count;
            }
            else
            {
                coldCountThreadIds ??= [];
                coldCountThreadIds.Add(tid);
            }
        }

        if (coldCountThreadIds is { Count: > 0 })
        {
            var fetchedCounts = await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => coldCountThreadIds.Contains(r.ThreadId))
                .GroupBy(r => r.ThreadId)
                .Select(g => new { ThreadId = g.Key, Count = g.Count() })
                .ToListAsync();
            foreach (var row in fetchedCounts)
            {
                memberCounts[row.ThreadId] = row.Count;
            }
        }

        var dmThreadIds = relations
            .Where(r => r.Thread.IsDirectMessage)
            .Select(r => r.ThreadId)
            .ToList();
        var dmPeers = dmThreadIds.Count == 0
            ? new Dictionary<int, User>()
            : (await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => dmThreadIds.Contains(r.ThreadId) && r.UserId != currentUserId)
                .Include(r => r.User)
                .ToListAsync())
                .GroupBy(r => r.ThreadId)
                .ToDictionary(g => g.Key, g => g.First().User);

        var collageGroupIds = relations
            .Where(r =>
                !r.Thread.IsDirectMessage &&
                string.Equals(r.Thread.IconFilePath, KahlaConsts.DefaultAvatarPath, StringComparison.Ordinal) &&
                (r.Thread.AllowMembersEnlistAllMembers ||
                 r.UserThreadRole == UserThreadRole.Admin ||
                 r.Thread.OwnerUserId == currentUserId))
            .Select(r => r.ThreadId)
            .ToList();
        var groupMemberAvatars = new Dictionary<int, List<(string UserId, DateTime JoinTime, string AvatarRelativePath)>>(collageGroupIds.Count);
        List<ThreadAccessSnapshot>? warmCollageSnapshots = null;
        List<int>? coldCollageIds = null;
        foreach (var gid in collageGroupIds)
        {
            var cachedSnap = memberCache.TryGetCachedSnapshot(gid);
            if (cachedSnap != null)
            {
                warmCollageSnapshots ??= [];
                warmCollageSnapshots.Add(cachedSnap);
            }
            else
            {
                coldCollageIds ??= [];
                coldCollageIds.Add(gid);
            }
        }

        if (warmCollageSnapshots is { Count: > 0 })
        {
            var warmUserIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var snap in warmCollageSnapshots)
            {
                foreach (var (uid, _) in snap.CollageTopMemberKeys)
                {
                    warmUserIds.Add(uid);
                }
            }

            var displayUsers = await userDisplayCache.GetUsersAsync(warmUserIds, dbContext);
            foreach (var snap in warmCollageSnapshots)
            {
                var rows = new List<(string UserId, DateTime JoinTime, string AvatarRelativePath)>(snap.CollageTopMemberKeys.Count);
                foreach (var (uid, joinTime) in snap.CollageTopMemberKeys)
                {
                    var avatar = displayUsers.TryGetValue(uid, out var info)
                        ? info.AvatarRelativePath
                        : Entities.User.DefaultAvatarPath;
                    rows.Add((uid, joinTime, avatar));
                }

                groupMemberAvatars[snap.ThreadId] = rows;
            }
        }

        if (coldCollageIds is { Count: > 0 })
        {
            var ownerByThreadId = relations
                .Where(r => !r.Thread.IsDirectMessage)
                .ToDictionary(r => r.ThreadId, r => r.Thread.OwnerUserId);
            var fetchedCollages = await ThreadReadService.LoadGroupCollageMembersAsync(
                dbContext,
                coldCollageIds,
                ownerByThreadId,
                memberCounts);
            foreach (var (tid, members) in fetchedCollages)
            {
                groupMemberAvatars[tid] = members;
            }
        }

        var blockedPeerIds = dmPeers.Count == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : (await dbContext.BlockRecords
                .AsNoTracking()
                .Where(b => b.CreatorId == currentUserId || b.TargetId == currentUserId)
                .Select(b => b.CreatorId == currentUserId ? b.TargetId : b.CreatorId)
                .Distinct()
                .ToListAsync()).ToHashSet(StringComparer.Ordinal);

        var items = relations.Select(r =>
        {
            var count = memberCounts.GetValueOrDefault(r.ThreadId, 1);
            dmPeers.TryGetValue(r.ThreadId, out var peer);
            var head = threadHeadBuffer.ResolveThreadHead(r.Thread, messageStorage);
            var memberAvatars = groupMemberAvatars.TryGetValue(r.ThreadId, out var memberRows)
                ? mapper.BuildGroupAvatarUrls(r.Thread, r, memberRows, HttpContext)
                : [];
            bool? peerIsOnline = peer != null
                ? !blockedPeerIds.Contains(peer.Id) && !peer.EnableHideMyOnlineStatus && realtimeHub.IsUserVisiblyOnline(peer.Id)
                : null;
            return mapper.ToThreadSummary(r.Thread, r, count, peer, HttpContext, head, memberAvatars, peerIsOnline);
        })
        .OrderByDescending(t => t.Pinned)
        .ThenByDescending(t => t.LastMessageTime ?? t.CreateTime)
        .ToList();

        return this.Protocol(new AiurCollection<ThreadSummaryView>(items)
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved your threads."
        });
    }

    [HttpPost("direct/{targetUserId}")]
    public async Task<IActionResult> CreateOrGetDirect([FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        if (currentUserId == targetUserId)
        {
            return this.Protocol(Code.InvalidInput, "You cannot start a direct message with yourself.");
        }

        var targetUser = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetUserId);
        if (targetUser == null)
        {
            return this.Protocol(Code.NotFound, "The target user was not found.");
        }

        var isBlocked = await dbContext.BlockRecords.AnyAsync(b =>
            (b.CreatorId == currentUserId && b.TargetId == targetUserId) ||
            (b.CreatorId == targetUserId && b.TargetId == currentUserId));
        if (isBlocked)
        {
            return this.Protocol(Code.Unauthorized, "Cannot start a conversation with a blocked user.");
        }

        var dmKey = KahlaApiMapper.BuildDirectMessageKey(currentUserId, targetUserId);
        var existing = await dbContext.ChatThreads
            .Include(t => t.Members)
            .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(t => t.DirectMessageKey == dmKey);

        if (existing != null)
        {
            var myRelation = existing.Members.FirstOrDefault(m => m.UserId == currentUserId);
            if (myRelation == null)
            {
                myRelation = new UserThreadRelation
                {
                    UserId = currentUserId,
                    ThreadId = existing.Id,
                    UserThreadRole = UserThreadRole.Member
                };
                dbContext.UserThreadRelations.Add(myRelation);
                await dbContext.SaveChangesAsync();
                memberCache.Invalidate(existing.Id);
            }

            var existingPeerOnline = !targetUser.EnableHideMyOnlineStatus && realtimeHub.IsUserVisiblyOnline(targetUser.Id);
            return this.Protocol(mapper.ToThreadDetail(
                existing, myRelation, existing.Members.Count, targetUser, HttpContext, "Direct message thread retrieved.",
                threadHeadBuffer.ResolveThreadHead(existing, messageStorage),
                peerIsOnline: existingPeerOnline));
        }

        if (!targetUser.AllowHardInvitation)
        {
            var targetKnowsMe = await dbContext.ContactRecords.AnyAsync(c =>
                c.CreatorId == targetUserId && c.TargetId == currentUserId);
            if (!targetKnowsMe)
            {
                return this.Protocol(Code.Unauthorized, "This user does not allow direct invitations from non-contacts.");
            }
        }

        var thread = new ChatThread
        {
            Name = targetUser.DisplayName,
            IconFilePath = targetUser.AvatarRelativePath,
            IsDirectMessage = true,
            DirectMessageKey = dmKey,
            OwnerUserId = null,
            AllowDirectJoinWithoutInvitation = false,
            AllowSearchByName = false,
            AllowMemberSoftInvitation = false,
            AllowMembersSendMessages = true,
            AllowMembersEnlistAllMembers = true
        };
        dbContext.ChatThreads.Add(thread);
        await dbContext.SaveChangesAsync();

        var myNewRelation = new UserThreadRelation
        {
            UserId = currentUserId,
            ThreadId = thread.Id,
            UserThreadRole = UserThreadRole.Member
        };
        var targetRelation = new UserThreadRelation
        {
            UserId = targetUserId,
            ThreadId = thread.Id,
            UserThreadRole = UserThreadRole.Member
        };
        dbContext.UserThreadRelations.AddRange(myNewRelation, targetRelation);
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(thread.Id);

        var newPeerOnline = !targetUser.EnableHideMyOnlineStatus && realtimeHub.IsUserVisiblyOnline(targetUser.Id);
        return this.Protocol(mapper.ToThreadDetail(
            thread, myNewRelation, memberCount: 2, targetUser, HttpContext, "Direct message thread created.",
            peerIsOnline: newPeerOnline));
    }

    [HttpPost("group")]
    public async Task<IActionResult> CreateGroup([FromBody] CreateGroupThreadRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var isThreadManager = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanManageThreads);
        var allowCreateGroup = await globalSettingsService.GetBoolSettingAsync(SettingsMap.AllowUserCreateGroup);
        if (!allowCreateGroup && !isThreadManager)
        {
            return this.Protocol(Code.Unauthorized, "Creating new group threads is currently disabled by the server administrator.");
        }

        if (!isThreadManager)
        {
            const int maxOwnedGroupsPerUser = 100;
            var ownedGroupCount = await dbContext.ChatThreads
                .AsNoTracking()
                .CountAsync(t => !t.IsDirectMessage && t.OwnerUserId == currentUserId);
            if (ownedGroupCount >= maxOwnedGroupsPerUser)
            {
                return this.Protocol(Code.TooManyRequests, $"You can own at most {maxOwnedGroupsPerUser} group threads.");
            }
        }

        var trimmedName = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            return this.Protocol(Code.InvalidInput, "Group name cannot be empty.");
        }

        var thread = new ChatThread
        {
            Name = trimmedName,
            IsDirectMessage = false,
            DirectMessageKey = null,
            OwnerUserId = currentUserId,
            AllowDirectJoinWithoutInvitation = request.AllowDirectJoinWithoutInvitation,
            AllowSearchByName = request.AllowSearchByName,
            AllowMemberSoftInvitation = request.AllowMemberSoftInvitation,
            AllowMembersSendMessages = request.AllowMembersSendMessages,
            AllowMembersEnlistAllMembers = request.AllowMembersEnlistAllMembers
        };
        dbContext.ChatThreads.Add(thread);
        await dbContext.SaveChangesAsync();

        var ownerRelation = new UserThreadRelation
        {
            UserId = currentUserId,
            ThreadId = thread.Id,
            UserThreadRole = UserThreadRole.Admin
        };
        dbContext.UserThreadRelations.Add(ownerRelation);
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(thread.Id);

        var ownerAvatar = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == currentUserId)
            .Select(u => u.AvatarRelativePath)
            .FirstOrDefaultAsync() ?? Entities.User.DefaultAvatarPath;
        var memberAvatars = mapper.BuildGroupAvatarUrls(
            thread,
            ownerRelation,
            [(currentUserId, ownerRelation.JoinTime, ownerAvatar)],
            HttpContext);

        return this.Protocol(mapper.ToThreadDetail(
            thread, ownerRelation, memberCount: 1, peerUser: null, HttpContext, "Group thread created.",
            memberAvatarUrls: memberAvatars));
    }

    [HttpGet("{threadId:int}")]
    public async Task<IActionResult> Details([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        var myRelation = await dbContext.UserThreadRelations
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of this thread.");
        }

        var memberCount = await dbContext.UserThreadRelations
            .AsNoTracking()
            .CountAsync(r => r.ThreadId == threadId);
        var peer = thread.IsDirectMessage
            ? await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => r.ThreadId == threadId && r.UserId != currentUserId)
                .Select(r => r.User)
                .FirstOrDefaultAsync()
            : null;
        var memberAvatars = await threadReadService.LoadSingleGroupCollageAvatarsAsync(thread, myRelation, HttpContext);
        var peerBlocked = peer != null && await dbContext.BlockRecords
            .AsNoTracking()
            .AnyAsync(b =>
                (b.CreatorId == currentUserId && b.TargetId == peer.Id) ||
                (b.CreatorId == peer.Id && b.TargetId == currentUserId));
        bool? peerIsOnline = peer != null
            ? !peerBlocked && !peer.EnableHideMyOnlineStatus && realtimeHub.IsUserVisiblyOnline(peer.Id)
            : null;
        return this.Protocol(mapper.ToThreadDetail(
            thread, myRelation, memberCount, peer, HttpContext, "Thread details retrieved.",
            threadHeadBuffer.ResolveThreadHead(thread, messageStorage),
            memberAvatars,
            peerIsOnline));
    }

    [HttpPut("{threadId:int}")]
    public async Task<IActionResult> Update([FromRoute] int threadId, [FromBody] UpdateThreadRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Direct message threads cannot be edited.");
        }

        var myRelation = await dbContext.UserThreadRelations
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId);
        if (myRelation == null || (myRelation.UserThreadRole != UserThreadRole.Admin && thread.OwnerUserId != currentUserId))
        {
            return this.Protocol(Code.Unauthorized, "Only thread administrators can update thread settings.");
        }

        if (request.Name != null)
        {
            var trimmed = request.Name.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return this.Protocol(Code.InvalidInput, "Thread name cannot be empty.");
            }
            thread.Name = trimmed;
        }

        if (request.IconFilePath != null)
        {
            var normalizedIcon = ChatStorageCleanupService.NormalizeScopedLogicalPath(request.IconFilePath);
            if (normalizedIcon == null ||
                (normalizedIcon != KahlaConsts.DefaultAvatarPath &&
                 !normalizedIcon.StartsWith($"thread-icons/{threadId}/", StringComparison.Ordinal)))
            {
                return this.Protocol(Code.InvalidInput, "Thread icon path must belong to this thread's icon folder.");
            }

            if (normalizedIcon != KahlaConsts.DefaultAvatarPath &&
                !System.IO.File.Exists(storageService.GetFilePhysicalPath(normalizedIcon, isVault: false)))
            {
                return this.Protocol(Code.NotFound, "Uploaded thread icon file was not found.");
            }

            thread.IconFilePath = normalizedIcon;
        }

        if (request.AllowDirectJoinWithoutInvitation.HasValue)
            thread.AllowDirectJoinWithoutInvitation = request.AllowDirectJoinWithoutInvitation.Value;
        if (request.AllowSearchByName.HasValue)
            thread.AllowSearchByName = request.AllowSearchByName.Value;
        if (request.AllowMemberSoftInvitation.HasValue)
            thread.AllowMemberSoftInvitation = request.AllowMemberSoftInvitation.Value;
        if (request.AllowMembersSendMessages.HasValue)
            thread.AllowMembersSendMessages = request.AllowMembersSendMessages.Value;
        if (request.AllowMembersEnlistAllMembers.HasValue)
            thread.AllowMembersEnlistAllMembers = request.AllowMembersEnlistAllMembers.Value;

        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(threadId);
        var memberCount = await dbContext.UserThreadRelations
            .AsNoTracking()
            .CountAsync(r => r.ThreadId == threadId);
        var memberAvatars = await threadReadService.LoadSingleGroupCollageAvatarsAsync(thread, myRelation, HttpContext);
        return this.Protocol(mapper.ToThreadDetail(
            thread, myRelation, memberCount, peerUser: null, HttpContext, "Thread updated.",
            threadHeadBuffer.ResolveThreadHead(thread, messageStorage),
            memberAvatars));
    }

    [HttpPut("{threadId:int}/me")]
    public async Task<IActionResult> UpdateMyState([FromRoute] int threadId, [FromBody] UpdateMyThreadStateRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var hasMetadataUpdate = request.Muted.HasValue || request.Pinned.HasValue;
        if (!hasMetadataUpdate)
        {
            var snapshot = await memberCache.GetAccessSnapshotAsync(threadId, dbContext);
            if (snapshot == null || !snapshot.MembersByUserId.ContainsKey(currentUserId))
            {
                return this.Protocol(Code.NotFound, "You are not a member of this thread.");
            }

            if (request.ReadMessageIndex.HasValue && request.ReadMessageIndex.Value > 0)
            {
                var totalCount = messageStorage.GetCount(threadId);
                var clampedReadIndex = Math.Min(request.ReadMessageIndex.Value, totalCount);
                if (clampedReadIndex > 0)
                {
                    readIndexBuffer.RecordRead(currentUserId, threadId, clampedReadIndex);
                }
            }

            return this.Protocol(Code.JobDone, "Updated thread state.");
        }

        var myRelation = await dbContext.UserThreadRelations
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.NotFound, "You are not a member of this thread.");
        }

        if (request.Muted.HasValue) myRelation.Muted = request.Muted.Value;
        if (request.Pinned.HasValue) myRelation.Pinned = request.Pinned.Value;
        var currentTotalCount = messageStorage.GetCount(threadId);
        var effectiveReadIndex = readIndexBuffer.GetEffectiveReadIndex(currentUserId, threadId, myRelation.ReadMessageIndex);
        if (request.ReadMessageIndex.HasValue)
        {
            var clampedRequestIndex = Math.Min(request.ReadMessageIndex.Value, currentTotalCount);
            if (clampedRequestIndex > effectiveReadIndex)
            {
                effectiveReadIndex = clampedRequestIndex;
            }
        }

        if (effectiveReadIndex > myRelation.ReadMessageIndex)
        {
            myRelation.ReadMessageIndex = effectiveReadIndex;
        }

        await dbContext.SaveChangesAsync();
        if (request.ReadMessageIndex.HasValue && effectiveReadIndex > 0)
        {
            readIndexBuffer.RecordRead(currentUserId, threadId, effectiveReadIndex);
        }

        if (request.Muted.HasValue)
        {
            memberCache.Invalidate(threadId);
        }

        return this.Protocol(Code.JobDone, "Updated thread state.");
    }

    [HttpDelete("{threadId:int}")]
    public async Task<IActionResult> Dissolve([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads.FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Direct message threads cannot be dissolved.");
        }

        if (thread.OwnerUserId != currentUserId)
        {
            return this.Protocol(Code.Unauthorized, "Only the thread owner can dissolve this thread.");
        }

        var hasLegalHold = await dbContext.Reports
            .AsNoTracking()
            .AnyAsync(r => r.TargetThreadId == threadId && r.LegalHold);
        if (hasLegalHold)
        {
            return this.Protocol(Code.Conflict, "This conversation is under an active legal hold and cannot be dissolved.");
        }

        var memberUserIds = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == threadId)
            .Select(r => r.UserId)
            .ToListAsync();

        dbContext.ChatThreads.Remove(thread);
        await dbContext.SaveChangesAsync();
        await threadLifecycle.OnThreadDissolvedAsync(threadId, memberUserIds);
        return this.Protocol(Code.JobDone, "Thread dissolved.");
    }
}

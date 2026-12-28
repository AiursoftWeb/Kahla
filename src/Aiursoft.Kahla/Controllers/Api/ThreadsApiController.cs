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
    ChatStorageCleanupService chatStorageCleanup,
    SoftInviteTokenService softInviteTokens,
    MessageStorageService messageStorage,
    ThreadMemberCacheService memberCache,
    UserDisplayCacheService userDisplayCache,
    ReadIndexWriteBehindService readIndexBuffer,
    ThreadHeadWriteBehindService threadHeadBuffer,
    KahlaRealtimeHub realtimeHub,
    GlobalSettingsService globalSettingsService) : ControllerBase
{
    private async Task<IReadOnlyList<string>> LoadGroupCollageAvatarsAsync(
        ChatThread thread,
        UserThreadRelation myRelation)
    {
        if (thread.IsDirectMessage || KahlaApiMapper.HasCustomGroupIcon(thread))
        {
            return [];
        }

        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == myRelation.UserId;
        if (!thread.AllowMembersEnlistAllMembers && !isAdminOrOwner)
        {
            return [];
        }

        var topMembers = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == thread.Id)
            .OrderByDescending(m => m.UserId == thread.OwnerUserId)
            .ThenBy(m => m.JoinTime)
            .ThenBy(m => m.UserId)
            .Take(9)
            .Select(m => new { m.UserId, m.JoinTime, m.User.AvatarRelativePath })
            .ToListAsync();

        return mapper.BuildGroupAvatarUrls(
            thread,
            myRelation,
            topMembers.Select(m => (m.UserId, m.JoinTime, m.AvatarRelativePath)),
            HttpContext);
    }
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
            var fetchedCollages = await dbContext.ChatThreads
                .AsNoTracking()
                .Where(t => coldCollageIds.Contains(t.Id))
                .Select(t => new
                {
                    t.Id,
                    Members = t.Members
                        .OrderByDescending(m => m.UserId == t.OwnerUserId)
                        .ThenBy(m => m.JoinTime)
                        .ThenBy(m => m.UserId)
                        .Take(9)
                        .Select(m => new { m.UserId, m.JoinTime, m.User.AvatarRelativePath })
                        .ToList()
                })
                .ToListAsync();
            foreach (var item in fetchedCollages)
            {
                groupMemberAvatars[item.Id] = item.Members
                    .Select(m => (m.UserId, m.JoinTime, m.AvatarRelativePath))
                    .ToList();
            }
        }

        var items = relations.Select(r =>
        {
            var count = memberCounts.GetValueOrDefault(r.ThreadId, 1);
            dmPeers.TryGetValue(r.ThreadId, out var peer);
            var head = threadHeadBuffer.ResolveThreadHead(r.Thread, messageStorage);
            var memberAvatars = groupMemberAvatars.TryGetValue(r.ThreadId, out var memberRows)
                ? mapper.BuildGroupAvatarUrls(r.Thread, r, memberRows, HttpContext)
                : [];
            bool? peerIsOnline = peer != null
                ? !peer.EnableHideMyOnlineStatus && realtimeHub.IsUserVisiblyOnline(peer.Id)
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
        var allowCreateGroup = await globalSettingsService.GetBoolSettingAsync(SettingsMap.AllowUserCreateGroup);
        if (!allowCreateGroup && !User.HasClaim(AppPermissions.Type, AppPermissionNames.CanManageThreads))
        {
            return this.Protocol(Code.Unauthorized, "Creating new group threads is currently disabled by the server administrator.");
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
        var memberAvatars = await LoadGroupCollageAvatarsAsync(thread, myRelation);
        bool? peerIsOnline = peer != null
            ? !peer.EnableHideMyOnlineStatus && realtimeHub.IsUserVisiblyOnline(peer.Id)
            : null;
        return this.Protocol(mapper.ToThreadDetail(
            thread, myRelation, memberCount, peer, HttpContext, "Thread details retrieved.",
            threadHeadBuffer.ResolveThreadHead(thread, messageStorage),
            memberAvatars,
            peerIsOnline));
    }

    [HttpGet("{threadId:int}/members")]
    public async Task<IActionResult> Members(
        [FromRoute] int threadId,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 100)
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

        var clampedSkip = Math.Max(0, skip);
        var clampedTake = Math.Clamp(take, 1, 200);
        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == currentUserId;
        var query = dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == threadId);
        if (!thread.AllowMembersEnlistAllMembers && !isAdminOrOwner)
        {
            query = query.Where(m => m.UserId == currentUserId || m.UserId == thread.OwnerUserId);
        }

        var memberRows = await query
            .OrderByDescending(m => m.UserId == thread.OwnerUserId)
            .ThenBy(m => m.UserThreadRole)
            .ThenBy(m => m.JoinTime)
            .ThenBy(m => m.UserId)
            .Skip(clampedSkip)
            .Take(clampedTake)
            .Include(m => m.User)
            .ToListAsync();

        var members = memberRows
            .Select(m => new ThreadMemberView
            {
                User = mapper.ToPublicUser(m.User, HttpContext),
                Role = m.UserThreadRole,
                IsOwner = m.UserId == thread.OwnerUserId,
                Banned = m.Banned,
                JoinTime = m.JoinTime
            })
            .ToList();

        return this.Protocol(new AiurCollection<ThreadMemberView>(members)
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved thread members."
        });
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
        var memberAvatars = await LoadGroupCollageAvatarsAsync(thread, myRelation);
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
                readIndexBuffer.RecordRead(currentUserId, threadId, request.ReadMessageIndex.Value);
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
        var effectiveReadIndex = readIndexBuffer.GetEffectiveReadIndex(currentUserId, threadId, myRelation.ReadMessageIndex);
        if (request.ReadMessageIndex.HasValue && request.ReadMessageIndex.Value > effectiveReadIndex)
        {
            effectiveReadIndex = request.ReadMessageIndex.Value;
        }

        if (effectiveReadIndex > myRelation.ReadMessageIndex)
        {
            myRelation.ReadMessageIndex = effectiveReadIndex;
        }

        await dbContext.SaveChangesAsync();
        if (request.ReadMessageIndex.HasValue && request.ReadMessageIndex.Value > 0)
        {
            readIndexBuffer.RecordRead(currentUserId, threadId, effectiveReadIndex);
        }

        if (request.Muted.HasValue)
        {
            memberCache.Invalidate(threadId);
        }

        return this.Protocol(Code.JobDone, "Updated thread state.");
    }

    [HttpPost("{threadId:int}/join")]
    public async Task<IActionResult> Join([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage || !thread.AllowDirectJoinWithoutInvitation)
        {
            return this.Protocol(Code.Unauthorized, "This thread does not allow direct joining without an invitation.");
        }

        var alreadyMember = await dbContext.UserThreadRelations
            .AsNoTracking()
            .AnyAsync(r => r.ThreadId == thread.Id && r.UserId == currentUserId);
        if (alreadyMember)
        {
            return this.Protocol(Code.NoActionTaken, "You are already a member of this thread.");
        }

        dbContext.UserThreadRelations.Add(new UserThreadRelation
        {
            UserId = currentUserId,
            ThreadId = thread.Id,
            UserThreadRole = UserThreadRole.Member
        });
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(thread.Id);
        return this.Protocol(Code.JobDone, "Successfully joined thread.");
    }

    [HttpPost("{threadId:int}/soft-invite")]
    public async Task<IActionResult> CreateSoftInvite(
        [FromRoute] int threadId,
        [FromBody] CreateSoftInviteRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var invitedUserId = request.InvitedUserId.Trim();
        if (currentUserId == invitedUserId)
        {
            return this.Protocol(Code.InvalidInput, "You cannot issue a soft invite to yourself.");
        }

        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Cannot issue soft invites for a direct message thread.");
        }

        var myRelation = await dbContext.UserThreadRelations
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of this thread.");
        }

        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == currentUserId;
        if (myRelation.Banned || (!isAdminOrOwner && !thread.AllowMemberSoftInvitation))
        {
            return this.Protocol(Code.Unauthorized, "You do not have permission to invite members to this thread.");
        }

        var targetUser = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == invitedUserId);
        if (targetUser == null)
        {
            return this.Protocol(Code.NotFound, "Target user not found.");
        }

        var targetAlreadyMember = await dbContext.UserThreadRelations
            .AsNoTracking()
            .AnyAsync(r => r.ThreadId == threadId && r.UserId == invitedUserId);
        if (targetAlreadyMember)
        {
            return this.Protocol(Code.Conflict, "User is already a member of this thread.");
        }

        var isBlocked = await dbContext.BlockRecords.AnyAsync(b =>
            (b.CreatorId == currentUserId && b.TargetId == invitedUserId) ||
            (b.CreatorId == invitedUserId && b.TargetId == currentUserId));
        if (isBlocked)
        {
            return this.Protocol(Code.Unauthorized, "Cannot invite a blocked user.");
        }

        var dmKey = KahlaApiMapper.BuildDirectMessageKey(currentUserId, invitedUserId);
        var canSendDirectMessage = targetUser.AllowHardInvitation ||
                                   await dbContext.ChatThreads.AsNoTracking().AnyAsync(t => t.DirectMessageKey == dmKey) ||
                                   await dbContext.ContactRecords.AsNoTracking().AnyAsync(c => c.CreatorId == invitedUserId && c.TargetId == currentUserId);

        var inviterDisplayName = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == currentUserId)
            .Select(u => u.DisplayName)
            .FirstOrDefaultAsync() ?? string.Empty;
        var memberCount = await dbContext.UserThreadRelations
            .AsNoTracking()
            .CountAsync(r => r.ThreadId == threadId);

        var (token, expireTimeUtc) = softInviteTokens.CreateToken(thread.Id, currentUserId, invitedUserId);
        return this.Protocol(new CreateSoftInviteResponse
        {
            Code = Code.JobDone,
            Message = "Successfully created soft invite token.",
            Token = token,
            ThreadId = thread.Id,
            ThreadName = thread.Name,
            ThreadIconUrl = $"{storageService.RelativePathToInternetUrl(thread.IconFilePath, HttpContext)}?w=128&square=true",
            MemberCount = memberCount,
            InviterId = currentUserId,
            InviterDisplayName = inviterDisplayName,
            InvitedUserId = invitedUserId,
            CanSendDirectMessage = canSendDirectMessage,
            ExpireTime = expireTimeUtc
        });
    }

    [HttpPost("soft-invite/inspect")]
    public async Task<IActionResult> InspectSoftInvite([FromBody] SoftInviteTokenRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var validation = await ValidateSoftInviteAsync(request.Token, currentUserId);
        if (validation.Code != Code.JobDone || validation.Thread == null || validation.Inviter == null)
        {
            return this.Protocol(validation.Code, validation.Message);
        }

        var alreadyJoined = await dbContext.UserThreadRelations
            .AsNoTracking()
            .AnyAsync(r => r.ThreadId == validation.Thread.Id && r.UserId == currentUserId);
        var memberCount = await dbContext.UserThreadRelations
            .AsNoTracking()
            .CountAsync(r => r.ThreadId == validation.Thread.Id);
        return this.Protocol(new SoftInvitePreviewResponse
        {
            Code = Code.ResultShown,
            Message = "Soft invite token is valid.",
            ThreadId = validation.Thread.Id,
            ThreadName = validation.Thread.Name,
            ThreadIconUrl = $"{storageService.RelativePathToInternetUrl(validation.Thread.IconFilePath, HttpContext)}?w=128&square=true",
            MemberCount = memberCount,
            Inviter = mapper.ToPublicUser(validation.Inviter, HttpContext),
            ExpireTime = validation.ExpireTimeUtc,
            AlreadyJoined = alreadyJoined
        });
    }

    [HttpPost("soft-invite/complete")]
    public async Task<IActionResult> CompleteSoftInvite([FromBody] SoftInviteTokenRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var validation = await ValidateSoftInviteAsync(request.Token, currentUserId);
        if (validation.Code != Code.JobDone || validation.Thread == null)
        {
            return this.Protocol(validation.Code, validation.Message);
        }

        var thread = validation.Thread;
        var alreadyJoined = await dbContext.UserThreadRelations
            .AsNoTracking()
            .AnyAsync(r => r.ThreadId == thread.Id && r.UserId == currentUserId);
        if (alreadyJoined)
        {
            return this.Protocol(Code.Conflict, "You are already a member of this thread.");
        }

        var newRelation = new UserThreadRelation
        {
            UserId = currentUserId,
            ThreadId = thread.Id,
            UserThreadRole = UserThreadRole.Member
        };
        dbContext.UserThreadRelations.Add(newRelation);
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(thread.Id);

        var head = threadHeadBuffer.ResolveThreadHead(thread, messageStorage);
        await realtimeHub.NotifyUserThreadUpdatedAsync(
            currentUserId,
            thread.Id,
            head.TotalCount,
            head.LastMessage?.Preview,
            head.LastMessage?.SendTime,
            head.LastMessage?.SenderId);

        var memberCount = await dbContext.UserThreadRelations
            .AsNoTracking()
            .CountAsync(r => r.ThreadId == thread.Id);
        var memberAvatars = await LoadGroupCollageAvatarsAsync(thread, newRelation);

        return this.Protocol(mapper.ToThreadDetail(
            thread,
            newRelation,
            memberCount,
            peerUser: null,
            HttpContext,
            "Successfully accepted soft invitation and joined thread.",
            head,
            memberAvatars));
    }

    private async Task<(Code Code, string Message, ChatThread? Thread, User? Inviter, DateTime ExpireTimeUtc)> ValidateSoftInviteAsync(
        string token,
        string currentUserId)
    {
        if (!softInviteTokens.TryValidateToken(token, out var grant, out var expireTimeUtc))
        {
            return (Code.Unauthorized, "Invalid or expired soft invite token.", null, null, default);
        }

        if (grant.InvitedUserId != currentUserId)
        {
            return (Code.Unauthorized, "This invitation token was not issued for your account.", null, null, default);
        }

        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == grant.ThreadId);
        if (thread == null)
        {
            return (Code.NotFound, "Thread not found.", null, null, default);
        }

        if (thread.IsDirectMessage)
        {
            return (Code.InvalidInput, "Direct message threads do not support soft invites.", null, null, default);
        }

        var inviterRelation = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.ThreadId == grant.ThreadId && r.UserId == grant.InviterId);
        if (inviterRelation == null || inviterRelation.Banned)
        {
            return (Code.Unauthorized, "The inviter is no longer authorized to invite members to this thread.", null, null, default);
        }

        var inviterIsAdminOrOwner = inviterRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == grant.InviterId;
        if (!inviterIsAdminOrOwner && !thread.AllowMemberSoftInvitation)
        {
            return (Code.Unauthorized, "This thread no longer allows member soft invitations.", null, null, default);
        }

        var isBlocked = await dbContext.BlockRecords.AnyAsync(b =>
            (b.CreatorId == currentUserId && b.TargetId == grant.InviterId) ||
            (b.CreatorId == grant.InviterId && b.TargetId == currentUserId));
        if (isBlocked)
        {
            return (Code.Unauthorized, "Cannot accept an invitation from a blocked user.", null, null, default);
        }

        return (Code.JobDone, "Valid.", thread, inviterRelation.User, expireTimeUtc);
    }

    [HttpPost("{threadId:int}/leave")]
    public async Task<IActionResult> Leave([FromRoute] int threadId)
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
            return this.Protocol(Code.InvalidInput, "You cannot leave a direct message thread.");
        }

        var myRelation = await dbContext.UserThreadRelations
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.NotFound, "You are not a member of this thread.");
        }

        var memberCount = await dbContext.UserThreadRelations
            .AsNoTracking()
            .CountAsync(r => r.ThreadId == threadId);
        if (thread.OwnerUserId == currentUserId && memberCount > 1)
        {
            return this.Protocol(Code.Conflict, "Transfer thread ownership or dissolve the thread before leaving.");
        }

        var dissolvedByLastMember = memberCount == 1;
        if (dissolvedByLastMember)
        {
            dbContext.ChatThreads.Remove(thread);
        }
        else
        {
            dbContext.UserThreadRelations.Remove(myRelation);
        }

        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(threadId);
        if (dissolvedByLastMember)
        {
            readIndexBuffer.ClearForThread(threadId);
            threadHeadBuffer.ClearForThread(threadId);
            realtimeHub.RemoveThreadChannel(threadId);
            await messageStorage.DeleteThreadPartitionAsync(threadId);
            chatStorageCleanup.DeleteThreadStorageDirectories(threadId);
        }
        else
        {
            readIndexBuffer.ClearForUserInThread(currentUserId, threadId);
            realtimeHub.DetachUserFromThread(currentUserId, threadId);
        }

        return this.Protocol(Code.JobDone, "Successfully left thread.");
    }

    [HttpDelete("{threadId:int}/members/{targetUserId}")]
    public async Task<IActionResult> KickMember([FromRoute] int threadId, [FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        if (currentUserId == targetUserId)
        {
            return this.Protocol(Code.InvalidInput, "Use the leave endpoint to remove yourself from a thread.");
        }

        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Cannot kick members from a direct message thread.");
        }

        var myRelation = await dbContext.UserThreadRelations
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId);
        var targetRelation = await dbContext.UserThreadRelations
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == targetUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of this thread.");
        }

        if (targetRelation == null)
        {
            return this.Protocol(Code.NotFound, "Target user is not a member of this thread.");
        }

        if (thread.OwnerUserId == targetUserId)
        {
            return this.Protocol(Code.Unauthorized, "The thread owner cannot be kicked.");
        }

        var callerIsOwner = thread.OwnerUserId == currentUserId;
        var callerIsAdmin = myRelation.UserThreadRole == UserThreadRole.Admin;
        if (!callerIsOwner && (!callerIsAdmin || targetRelation.UserThreadRole == UserThreadRole.Admin))
        {
            return this.Protocol(Code.Unauthorized, "Insufficient permission to kick this member.");
        }

        dbContext.UserThreadRelations.Remove(targetRelation);
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(threadId);
        readIndexBuffer.ClearForUserInThread(targetUserId, threadId);
        realtimeHub.DetachUserFromThread(targetUserId, threadId);
        return this.Protocol(Code.JobDone, "Successfully removed member from thread.");
    }

    [HttpPut("{threadId:int}/members/{targetUserId}/role")]
    public async Task<IActionResult> SetMemberRole(
        [FromRoute] int threadId,
        [FromRoute] string targetUserId,
        [FromBody] PromoteMemberRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Direct message threads do not have administrative roles.");
        }

        if (thread.OwnerUserId != currentUserId)
        {
            return this.Protocol(Code.Unauthorized, "Only the thread owner can change member roles.");
        }

        if (targetUserId == currentUserId)
        {
            return this.Protocol(Code.InvalidInput, "You cannot change the owner's role directly.");
        }

        var targetRelation = await dbContext.UserThreadRelations
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == targetUserId);
        if (targetRelation == null)
        {
            return this.Protocol(Code.NotFound, "Target user is not a member of this thread.");
        }

        targetRelation.UserThreadRole = request.Role;
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(threadId);
        return this.Protocol(Code.JobDone, "Member role updated.");
    }

    [HttpPost("{threadId:int}/transfer-owner/{targetUserId}")]
    public async Task<IActionResult> TransferOwner([FromRoute] int threadId, [FromRoute] string targetUserId)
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
            return this.Protocol(Code.InvalidInput, "Direct message threads do not have an owner.");
        }

        if (thread.OwnerUserId != currentUserId)
        {
            return this.Protocol(Code.Unauthorized, "Only the thread owner can transfer ownership.");
        }

        if (targetUserId == currentUserId)
        {
            return this.Protocol(Code.NoActionTaken, "You are already the owner of this thread.");
        }

        var targetRelation = await dbContext.UserThreadRelations
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == targetUserId);
        if (targetRelation == null)
        {
            return this.Protocol(Code.NotFound, "Target user is not a member of this thread.");
        }

        thread.OwnerUserId = targetUserId;
        targetRelation.UserThreadRole = UserThreadRole.Admin;
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(threadId);
        return this.Protocol(Code.JobDone, "Thread ownership transferred.");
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

        dbContext.ChatThreads.Remove(thread);
        await dbContext.SaveChangesAsync();
        memberCache.Invalidate(threadId);
        readIndexBuffer.ClearForThread(threadId);
        threadHeadBuffer.ClearForThread(threadId);
        realtimeHub.RemoveThreadChannel(threadId);
        await messageStorage.DeleteThreadPartitionAsync(threadId);
        chatStorageCleanup.DeleteThreadStorageDirectories(threadId);
        return this.Protocol(Code.JobDone, "Thread dissolved.");
    }
}

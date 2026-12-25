using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin]
[Route("api/threads")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class ThreadsApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    KahlaApiMapper mapper,
    MessageStorageService messageStorage,
    KahlaRealtimeHub realtimeHub) : ControllerBase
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
            .ThenByDescending(r => r.Thread.CreateTime)
            .ToListAsync();

        var threadIds = relations.Select(r => r.ThreadId).ToList();
        var memberCounts = threadIds.Count == 0
            ? new Dictionary<int, int>()
            : await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => threadIds.Contains(r.ThreadId))
                .GroupBy(r => r.ThreadId)
                .Select(g => new { ThreadId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ThreadId, x => x.Count);

        var dmThreadIds = relations
            .Where(r => r.Thread.IsDirectMessage)
            .Select(r => r.ThreadId)
            .ToList();
        var dmPeers = dmThreadIds.Count == 0
            ? new Dictionary<int, User>()
            : await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => dmThreadIds.Contains(r.ThreadId) && r.UserId != currentUserId)
                .Include(r => r.User)
                .GroupBy(r => r.ThreadId)
                .ToDictionaryAsync(g => g.Key, g => g.First().User);

        var items = relations.Select(r =>
        {
            var count = memberCounts.GetValueOrDefault(r.ThreadId, 1);
            dmPeers.TryGetValue(r.ThreadId, out var peer);
            var head = messageStorage.GetThreadHead(r.ThreadId);
            return mapper.ToThreadSummary(r.Thread, r, count, peer, HttpContext, head);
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
            }

            return this.Protocol(mapper.ToThreadDetail(
                existing, myRelation, existing.Members.Count, targetUser, HttpContext, "Direct message thread retrieved.",
                messageStorage.GetThreadHead(existing.Id)));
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

        return this.Protocol(mapper.ToThreadDetail(
            thread, myNewRelation, memberCount: 2, targetUser, HttpContext, "Direct message thread created."));
    }

    [HttpPost("group")]
    public async Task<IActionResult> CreateGroup([FromBody] CreateGroupThreadRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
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

        return this.Protocol(mapper.ToThreadDetail(
            thread, ownerRelation, memberCount: 1, peerUser: null, HttpContext, "Group thread created."));
    }

    [HttpGet("{threadId:int}")]
    public async Task<IActionResult> Details([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .Include(t => t.Members)
            .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        var myRelation = thread.Members.FirstOrDefault(m => m.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of this thread.");
        }

        var peer = thread.IsDirectMessage
            ? thread.Members.FirstOrDefault(m => m.UserId != currentUserId)?.User
            : null;
        return this.Protocol(mapper.ToThreadDetail(
            thread, myRelation, thread.Members.Count, peer, HttpContext, "Thread details retrieved.",
            messageStorage.GetThreadHead(thread.Id)));
    }

    [HttpGet("{threadId:int}/members")]
    public async Task<IActionResult> Members([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .Include(t => t.Members)
            .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        var myRelation = thread.Members.FirstOrDefault(m => m.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of this thread.");
        }

        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == currentUserId;
        IEnumerable<UserThreadRelation> visibleRelations = thread.Members;
        if (!thread.AllowMembersEnlistAllMembers && !isAdminOrOwner)
        {
            visibleRelations = thread.Members.Where(m => m.UserId == currentUserId || m.UserId == thread.OwnerUserId);
        }

        var members = visibleRelations
            .OrderByDescending(m => m.UserId == thread.OwnerUserId)
            .ThenBy(m => m.UserThreadRole)
            .ThenBy(m => m.JoinTime)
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
            .Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Direct message threads cannot be edited.");
        }

        var myRelation = thread.Members.FirstOrDefault(m => m.UserId == currentUserId);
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
        return this.Protocol(mapper.ToThreadDetail(
            thread, myRelation, thread.Members.Count, peerUser: null, HttpContext, "Thread updated.",
            messageStorage.GetThreadHead(thread.Id)));
    }

    [HttpPut("{threadId:int}/me")]
    public async Task<IActionResult> UpdateMyState([FromRoute] int threadId, [FromBody] UpdateMyThreadStateRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var myRelation = await dbContext.UserThreadRelations
            .FirstOrDefaultAsync(r => r.ThreadId == threadId && r.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.NotFound, "You are not a member of this thread.");
        }

        if (request.Muted.HasValue) myRelation.Muted = request.Muted.Value;
        if (request.Pinned.HasValue) myRelation.Pinned = request.Pinned.Value;
        if (request.ReadMessageIndex.HasValue && request.ReadMessageIndex.Value > myRelation.ReadMessageIndex)
        {
            myRelation.ReadMessageIndex = request.ReadMessageIndex.Value;
        }

        await dbContext.SaveChangesAsync();
        return this.Protocol(Code.JobDone, "Updated thread state.");
    }

    [HttpPost("{threadId:int}/join")]
    public async Task<IActionResult> Join([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage || !thread.AllowDirectJoinWithoutInvitation)
        {
            return this.Protocol(Code.Unauthorized, "This thread does not allow direct joining without an invitation.");
        }

        if (thread.Members.Any(m => m.UserId == currentUserId))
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
        return this.Protocol(Code.JobDone, "Successfully joined thread.");
    }

    [HttpPost("{threadId:int}/invite/{targetUserId}")]
    public async Task<IActionResult> Invite([FromRoute] int threadId, [FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Cannot invite users to a direct message thread.");
        }

        var myRelation = thread.Members.FirstOrDefault(m => m.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.Unauthorized, "You are not a member of this thread.");
        }

        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == currentUserId;
        if (!isAdminOrOwner && (!thread.AllowMemberSoftInvitation || myRelation.Banned))
        {
            return this.Protocol(Code.Unauthorized, "You do not have permission to invite members to this thread.");
        }

        var targetUser = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetUserId);
        if (targetUser == null)
        {
            return this.Protocol(Code.NotFound, "Target user not found.");
        }

        if (thread.Members.Any(m => m.UserId == targetUserId))
        {
            return this.Protocol(Code.Conflict, "User is already a member of this thread.");
        }

        var isBlocked = await dbContext.BlockRecords.AnyAsync(b =>
            (b.CreatorId == currentUserId && b.TargetId == targetUserId) ||
            (b.CreatorId == targetUserId && b.TargetId == currentUserId));
        if (isBlocked)
        {
            return this.Protocol(Code.Unauthorized, "Cannot invite a blocked user.");
        }

        if (!targetUser.AllowHardInvitation)
        {
            var targetKnowsMe = await dbContext.ContactRecords.AnyAsync(c =>
                c.CreatorId == targetUserId && c.TargetId == currentUserId);
            if (!targetKnowsMe)
            {
                return this.Protocol(Code.Unauthorized, "This user does not allow invitations from non-contacts.");
            }
        }

        dbContext.UserThreadRelations.Add(new UserThreadRelation
        {
            UserId = targetUserId,
            ThreadId = thread.Id,
            UserThreadRole = UserThreadRole.Member
        });
        await dbContext.SaveChangesAsync();
        return this.Protocol(Code.JobDone, "Successfully invited user to thread.");
    }

    [HttpPost("{threadId:int}/leave")]
    public async Task<IActionResult> Leave([FromRoute] int threadId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "You cannot leave a direct message thread.");
        }

        var myRelation = thread.Members.FirstOrDefault(m => m.UserId == currentUserId);
        if (myRelation == null)
        {
            return this.Protocol(Code.NotFound, "You are not a member of this thread.");
        }

        if (thread.OwnerUserId == currentUserId && thread.Members.Count > 1)
        {
            return this.Protocol(Code.Conflict, "Transfer thread ownership or dissolve the thread before leaving.");
        }

        var dissolvedByLastMember = thread.Members.Count == 1;
        if (dissolvedByLastMember)
        {
            dbContext.ChatThreads.Remove(thread);
        }
        else
        {
            dbContext.UserThreadRelations.Remove(myRelation);
        }

        await dbContext.SaveChangesAsync();
        if (dissolvedByLastMember)
        {
            realtimeHub.RemoveThreadChannel(threadId);
            await messageStorage.DeleteThreadPartitionAsync(threadId);
        }
        else
        {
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
            .Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.Id == threadId);
        if (thread == null)
        {
            return this.Protocol(Code.NotFound, "Thread not found.");
        }

        if (thread.IsDirectMessage)
        {
            return this.Protocol(Code.InvalidInput, "Cannot kick members from a direct message thread.");
        }

        var myRelation = thread.Members.FirstOrDefault(m => m.UserId == currentUserId);
        var targetRelation = thread.Members.FirstOrDefault(m => m.UserId == targetUserId);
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
            .Include(t => t.Members)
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

        var targetRelation = thread.Members.FirstOrDefault(m => m.UserId == targetUserId);
        if (targetRelation == null)
        {
            return this.Protocol(Code.NotFound, "Target user is not a member of this thread.");
        }

        targetRelation.UserThreadRole = request.Role;
        await dbContext.SaveChangesAsync();
        return this.Protocol(Code.JobDone, "Member role updated.");
    }

    [HttpPost("{threadId:int}/transfer-owner/{targetUserId}")]
    public async Task<IActionResult> TransferOwner([FromRoute] int threadId, [FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var thread = await dbContext.ChatThreads
            .Include(t => t.Members)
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

        var targetRelation = thread.Members.FirstOrDefault(m => m.UserId == targetUserId);
        if (targetRelation == null)
        {
            return this.Protocol(Code.NotFound, "Target user is not a member of this thread.");
        }

        thread.OwnerUserId = targetUserId;
        targetRelation.UserThreadRole = UserThreadRole.Admin;
        await dbContext.SaveChangesAsync();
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
        realtimeHub.RemoveThreadChannel(threadId);
        await messageStorage.DeleteThreadPartitionAsync(threadId);
        return this.Protocol(Code.JobDone, "Thread dissolved.");
    }
}

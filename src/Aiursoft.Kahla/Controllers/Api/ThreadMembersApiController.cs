using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

/// <summary>
/// Group thread membership listing, joining, leaving, kicking, role management, and ownership transfer.
/// </summary>
[Authorize]
[LimitPerMin(180)]
[Route("api/threads")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class ThreadMembersApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    KahlaApiMapper mapper,
    ThreadMemberCacheService memberCache,
    ThreadLifecycleService threadLifecycle) : ControllerBase
{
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

        var isBannedFromThread = await dbContext.ThreadBans
            .AsNoTracking()
            .AnyAsync(b => b.ThreadId == thread.Id && b.UserId == currentUserId);
        if (isBannedFromThread)
        {
            return this.Protocol(Code.Unauthorized, "You have been removed from this thread and cannot rejoin.");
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

        var hasLegalHold = memberCount == 1 && await dbContext.Reports
            .AsNoTracking()
            .AnyAsync(r => r.TargetThreadId == threadId && r.LegalHold);
        var dissolvedByLastMember = memberCount == 1 && !hasLegalHold;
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
            await threadLifecycle.OnThreadDissolvedAsync(threadId);
        }
        else
        {
            threadLifecycle.OnMemberRemoved(currentUserId, threadId);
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
        var existingBan = await dbContext.ThreadBans
            .AsNoTracking()
            .AnyAsync(b => b.ThreadId == threadId && b.UserId == targetUserId);
        if (!existingBan)
        {
            dbContext.ThreadBans.Add(new ThreadBan
            {
                ThreadId = threadId,
                UserId = targetUserId,
                BannedByUserId = currentUserId
            });
        }

        await dbContext.SaveChangesAsync();
        threadLifecycle.OnMemberRemoved(targetUserId, threadId);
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
}

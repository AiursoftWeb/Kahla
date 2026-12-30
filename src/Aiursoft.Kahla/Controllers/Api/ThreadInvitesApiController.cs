using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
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
/// Stateless HMAC-signed group soft-invite issuance, preview inspection, and acceptance.
/// </summary>
[Authorize]
[LimitPerMin(180)]
[Route("api/threads")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class ThreadInvitesApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    KahlaApiMapper mapper,
    StorageService storageService,
    SoftInviteTokenService softInviteTokens,
    MessageStorageService messageStorage,
    ThreadMemberCacheService memberCache,
    ThreadHeadWriteBehindService threadHeadBuffer,
    ThreadReadService threadReadService,
    KahlaRealtimeHub realtimeHub) : ControllerBase
{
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

        var existingBan = await dbContext.ThreadBans
            .FirstOrDefaultAsync(b => b.ThreadId == threadId && b.UserId == invitedUserId);
        if (existingBan != null)
        {
            if (!isAdminOrOwner)
            {
                return this.Protocol(Code.Unauthorized, "This user has been removed from the thread and can only be re-invited by a thread administrator.");
            }

            // Explicit re-invitation by Owner/Admin lifts the thread kick ban.
            dbContext.ThreadBans.Remove(existingBan);
            await dbContext.SaveChangesAsync();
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
        var memberAvatars = await threadReadService.LoadSingleGroupCollageAvatarsAsync(thread, newRelation, HttpContext);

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

        var isBannedFromThread = await dbContext.ThreadBans
            .AsNoTracking()
            .AnyAsync(b => b.ThreadId == grant.ThreadId && b.UserId == currentUserId);
        if (isBannedFromThread)
        {
            return (Code.Unauthorized, "You have been removed from this thread and cannot rejoin.", null, null, default);
        }

        return (Code.JobDone, "Valid.", thread, inviterRelation.User, expireTimeUtc);
    }
}

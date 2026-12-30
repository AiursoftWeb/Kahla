using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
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
[Route("api/blocks")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class BlocksApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    ThreadMemberCacheService memberCache,
    KahlaRealtimeHub realtimeHub,
    KahlaApiMapper mapper) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var currentUserId = userManager.GetUserId(User)!;
        var blocks = await dbContext.BlockRecords
            .AsNoTracking()
            .Where(b => b.CreatorId == currentUserId)
            .Include(b => b.Target)
            .OrderByDescending(b => b.AddTime)
            .ToListAsync();

        var items = blocks
            .Select(b => new BlockView
            {
                User = mapper.ToPublicUser(b.Target, HttpContext),
                AddTime = b.AddTime
            })
            .ToList();

        return this.Protocol(new AiurCollection<BlockView>(items)
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved your block list."
        });
    }

    [HttpPost("{targetUserId}")]
    public async Task<IActionResult> Block([FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        if (currentUserId == targetUserId)
        {
            return this.Protocol(Code.InvalidInput, "You cannot block yourself.");
        }

        var targetExists = await dbContext.Users.AnyAsync(u => u.Id == targetUserId);
        if (!targetExists)
        {
            return this.Protocol(Code.NotFound, "The target user was not found.");
        }

        var alreadyBlocked = await dbContext.BlockRecords.AnyAsync(b =>
            b.CreatorId == currentUserId && b.TargetId == targetUserId);
        if (alreadyBlocked)
        {
            return this.Protocol(Code.NoActionTaken, "This user is already blocked.");
        }

        // Remove bilateral contact records so the blocked user also stops seeing presence via contacts.
        var relatedContacts = await dbContext.ContactRecords
            .Where(c =>
                (c.CreatorId == currentUserId && c.TargetId == targetUserId) ||
                (c.CreatorId == targetUserId && c.TargetId == currentUserId))
            .ToListAsync();
        if (relatedContacts.Count > 0)
        {
            dbContext.ContactRecords.RemoveRange(relatedContacts);
        }

        dbContext.BlockRecords.Add(new BlockRecord
        {
            CreatorId = currentUserId,
            TargetId = targetUserId
        });
        await dbContext.SaveChangesAsync();
        memberCache.InvalidateDirectMessageBetween(currentUserId, targetUserId);
        await realtimeHub.BroadcastPresenceAsync([targetUserId], currentUserId, isOnline: false);
        await realtimeHub.BroadcastPresenceAsync([currentUserId], targetUserId, isOnline: false);
        return this.Protocol(Code.JobDone, "Successfully blocked user.");
    }

    [HttpDelete("{targetUserId}")]
    public async Task<IActionResult> Unblock([FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var record = await dbContext.BlockRecords
            .FirstOrDefaultAsync(b => b.CreatorId == currentUserId && b.TargetId == targetUserId);
        if (record == null)
        {
            return this.Protocol(Code.NotFound, "Block record not found.");
        }

        dbContext.BlockRecords.Remove(record);
        await dbContext.SaveChangesAsync();
        memberCache.InvalidateDirectMessageBetween(currentUserId, targetUserId);
        return this.Protocol(Code.JobDone, "Successfully unblocked user.");
    }
}

using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin(120)]
[Route("api/contacts")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class ContactsApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    KahlaApiMapper mapper,
    KahlaRealtimeHub realtimeHub) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var currentUserId = userManager.GetUserId(User)!;
        var blockedUserIds = (await dbContext.BlockRecords
            .AsNoTracking()
            .Where(b => b.CreatorId == currentUserId || b.TargetId == currentUserId)
            .Select(b => b.CreatorId == currentUserId ? b.TargetId : b.CreatorId)
            .Distinct()
            .ToListAsync()).ToHashSet(StringComparer.Ordinal);
        var contacts = await dbContext.ContactRecords
            .AsNoTracking()
            .Where(c => c.CreatorId == currentUserId)
            .Include(c => c.Target)
            .OrderByDescending(c => c.AddTime)
            .ToListAsync();

        var items = contacts
            .Select(c => new ContactView
            {
                User = mapper.ToPublicUser(
                    c.Target,
                    HttpContext,
                    !blockedUserIds.Contains(c.TargetId) && realtimeHub.IsUserVisiblyOnline(c.TargetId)),
                AddTime = c.AddTime
            })
            .ToList();

        return this.Protocol(new AiurCollection<ContactView>(items)
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved your contacts."
        });
    }

    [HttpPost("{targetUserId}")]
    public async Task<IActionResult> Add([FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        if (currentUserId == targetUserId)
        {
            return this.Protocol(Code.InvalidInput, "You cannot add yourself as a contact.");
        }

        var targetUser = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetUserId);
        if (targetUser == null)
        {
            return this.Protocol(Code.NotFound, "The target user was not found.");
        }

        var blocked = await dbContext.BlockRecords.AnyAsync(b =>
            (b.CreatorId == currentUserId && b.TargetId == targetUserId) ||
            (b.CreatorId == targetUserId && b.TargetId == currentUserId));
        if (blocked)
        {
            return this.Protocol(Code.Unauthorized, "Cannot add a blocked user as a contact.");
        }

        var exists = await dbContext.ContactRecords.AnyAsync(c =>
            c.CreatorId == currentUserId && c.TargetId == targetUserId);
        if (exists)
        {
            return this.Protocol(Code.NoActionTaken, "This user is already in your contacts.");
        }

        dbContext.ContactRecords.Add(new ContactRecord
        {
            CreatorId = currentUserId,
            TargetId = targetUserId
        });
        await dbContext.SaveChangesAsync();
        return this.Protocol(Code.JobDone, "Successfully added contact.");
    }

    [HttpDelete("{targetUserId}")]
    public async Task<IActionResult> Remove([FromRoute] string targetUserId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var record = await dbContext.ContactRecords
            .FirstOrDefaultAsync(c => c.CreatorId == currentUserId && c.TargetId == targetUserId);
        if (record == null)
        {
            return this.Protocol(Code.NotFound, "Contact record not found.");
        }

        dbContext.ContactRecords.Remove(record);
        await dbContext.SaveChangesAsync();
        return this.Protocol(Code.JobDone, "Successfully removed contact.");
    }
}

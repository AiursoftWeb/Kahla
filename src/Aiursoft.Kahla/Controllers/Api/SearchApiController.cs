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
[LimitPerMin]
[Route("api/search")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class SearchApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    KahlaApiMapper mapper,
    KahlaRealtimeHub realtimeHub) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? query, [FromQuery] int take = 20)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return this.Protocol(Code.InvalidInput, "Search query is required.");
        }

        var term = query.Trim();
        var clampedTake = Math.Clamp(take, 1, 50);
        var currentUserId = userManager.GetUserId(User)!;

        var blockedUserIds = await dbContext.BlockRecords
            .AsNoTracking()
            .Where(b => b.CreatorId == currentUserId || b.TargetId == currentUserId)
            .Select(b => b.CreatorId == currentUserId ? b.TargetId : b.CreatorId)
            .ToListAsync();
        var blockedSet = blockedUserIds.ToHashSet();

        var lowerTerm = term.ToLowerInvariant();
        var matchedUsers = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.AllowSearchByName &&
                        u.Id != currentUserId &&
                        !blockedSet.Contains(u.Id) &&
                        ((u.UserName != null && u.UserName.ToLower().Contains(lowerTerm)) ||
                         u.DisplayName.ToLower().Contains(lowerTerm)))
            .OrderBy(u => u.DisplayName)
            .Take(clampedTake)
            .ToListAsync();

        var myThreadIds = (await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.UserId == currentUserId)
            .Select(r => r.ThreadId)
            .ToListAsync()).ToHashSet();

        var matchedThreads = await dbContext.ChatThreads
            .AsNoTracking()
            .Where(t => !t.IsDirectMessage &&
                        t.AllowSearchByName &&
                        t.Name.ToLower().Contains(lowerTerm))
            .Select(t => new
            {
                Thread = t,
                MemberCount = t.Members.Count
            })
            .OrderByDescending(x => x.MemberCount)
            .Take(clampedTake)
            .ToListAsync();

        return this.Protocol(new SearchResponse
        {
            Code = Code.ResultShown,
            Message = "Search completed.",
            Users = matchedUsers
                .Select(u => mapper.ToPublicUser(u, HttpContext, realtimeHub.IsUserVisiblyOnline(u.Id)))
                .ToList(),
            Threads = matchedThreads
                .Select(x => mapper.ToPublicThread(x.Thread, x.MemberCount, myThreadIds.Contains(x.Thread.Id), HttpContext))
                .ToList()
        });
    }
}

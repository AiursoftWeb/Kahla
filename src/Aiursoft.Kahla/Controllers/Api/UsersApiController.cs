using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin(120)]
[Route("api/users")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class UsersApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    KahlaApiMapper mapper,
    StorageService storageService,
    KahlaRealtimeHub realtimeHub) : ControllerBase
{
    [HttpGet("{userId}")]
    public async Task<IActionResult> Profile([FromRoute] string userId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var targetUser = await dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId);
        if (targetUser == null)
        {
            return this.Protocol(Code.NotFound, "The target user was not found.");
        }

        var isSelf = string.Equals(currentUserId, userId, StringComparison.Ordinal);
        var isKnownContact = false;
        var isBlockedByMe = false;
        var hasBlockedMe = false;
        int? directThreadId = null;
        var commonGroups = new List<CommonThreadView>();

        if (!isSelf)
        {
            isKnownContact = await dbContext.ContactRecords
                .AsNoTracking()
                .AnyAsync(c => c.CreatorId == currentUserId && c.TargetId == userId);

            var blockRows = await dbContext.BlockRecords
                .AsNoTracking()
                .Where(b =>
                    (b.CreatorId == currentUserId && b.TargetId == userId) ||
                    (b.CreatorId == userId && b.TargetId == currentUserId))
                .Select(b => new { b.CreatorId, b.TargetId })
                .ToListAsync();

            isBlockedByMe = blockRows.Any(b => b.CreatorId == currentUserId && b.TargetId == userId);
            hasBlockedMe = blockRows.Any(b => b.CreatorId == userId && b.TargetId == currentUserId);

            var dmKey = KahlaApiMapper.BuildDirectMessageKey(currentUserId, userId);
            directThreadId = await dbContext.ChatThreads
                .AsNoTracking()
                .Where(t => t.IsDirectMessage && t.DirectMessageKey == dmKey)
                .Select(t => (int?)t.Id)
                .FirstOrDefaultAsync();

            var myCommonRelations = await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => r.UserId == currentUserId &&
                            !r.Thread.IsDirectMessage &&
                            r.Thread.Members.Any(m => m.UserId == userId))
                .Include(r => r.Thread)
                .OrderByDescending(r => r.Thread.CreateTime)
                .Take(30)
                .ToListAsync();

            if (myCommonRelations.Count > 0)
            {
                var threadIds = myCommonRelations.Select(r => r.ThreadId).ToList();
                var memberCounts = await dbContext.UserThreadRelations
                    .AsNoTracking()
                    .Where(r => threadIds.Contains(r.ThreadId))
                    .GroupBy(r => r.ThreadId)
                    .Select(g => new { ThreadId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.ThreadId, x => x.Count);

                var collageGroupIds = myCommonRelations
                    .Where(r =>
                        !KahlaApiMapper.HasCustomGroupIcon(r.Thread) &&
                        (r.Thread.AllowMembersEnlistAllMembers ||
                         r.UserThreadRole == UserThreadRole.Admin ||
                         r.Thread.OwnerUserId == currentUserId))
                    .Select(r => r.ThreadId)
                    .ToList();

                var groupMemberAvatars = collageGroupIds.Count == 0
                    ? new Dictionary<int, List<(string UserId, DateTime JoinTime, string AvatarRelativePath)>>()
                    : (await dbContext.ChatThreads
                        .AsNoTracking()
                        .Where(t => collageGroupIds.Contains(t.Id))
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
                        .ToListAsync())
                        .ToDictionary(
                            x => x.Id,
                            x => x.Members.Select(m => (m.UserId, m.JoinTime, m.AvatarRelativePath)).ToList());

                foreach (var rel in myCommonRelations)
                {
                    var avatars = groupMemberAvatars.TryGetValue(rel.ThreadId, out var memberRows)
                        ? mapper.BuildGroupAvatarUrls(rel.Thread, rel, memberRows, HttpContext)
                        : [];

                    commonGroups.Add(new CommonThreadView
                    {
                        Id = rel.Thread.Id,
                        Name = rel.Thread.Name,
                        IconUrl = $"{storageService.RelativePathToInternetUrl(rel.Thread.IconFilePath, HttpContext)}?w=128&square=true",
                        HasCustomIcon = KahlaApiMapper.HasCustomGroupIcon(rel.Thread),
                        MemberAvatarUrls = avatars,
                        MemberCount = memberCounts.GetValueOrDefault(rel.ThreadId, 1)
                    });
                }
            }
        }

        bool? isOnline = isBlockedByMe || hasBlockedMe
            ? null
            : realtimeHub.IsUserVisiblyOnline(targetUser.Id);

        return this.Protocol(new UserProfileResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved user profile.",
            User = mapper.ToPublicUser(targetUser, HttpContext, isOnline),
            IsKnownContact = isKnownContact,
            IsBlockedByMe = isBlockedByMe,
            HasBlockedMe = hasBlockedMe,
            AllowHardInvitation = targetUser.AllowHardInvitation,
            DirectThreadId = directThreadId,
            CommonGroups = commonGroups
        });
    }
}

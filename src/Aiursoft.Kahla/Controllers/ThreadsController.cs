using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Models.ThreadsViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Aiursoft.Kahla.Controllers;

[Authorize(Policy = AppPermissionNames.CanManageThreads)]
[LimitPerMin]
public class ThreadsController(
    TemplateDbContext dbContext,
    MessageStorageService messageStorage,
    ThreadMemberCacheService memberCache,
    ThreadHeadWriteBehindService threadHeadBuffer,
    ThreadLifecycleService threadLifecycle,
    IStringLocalizer<ThreadsController> localizer) : Controller
{
    public const int PageSize = 50;
    public const int MembersPageSize = 50;

    [RenderInNavBar(
        NavGroupName = "Moderation",
        NavGroupOrder = 10,
        CascadedLinksGroupName = "Governance",
        CascadedLinksIcon = "shield-alert",
        CascadedLinksOrder = 1,
        LinkText = "Threads",
        LinkOrder = 2)]
    public async Task<IActionResult> Index(string? query = null, string kind = "all", int page = 1)
    {
        var normalizedKind = kind.Trim().ToLowerInvariant() switch
        {
            "group" => "group",
            "direct" => "direct",
            _ => "all"
        };

        var groupCount = await dbContext.ChatThreads.AsNoTracking().CountAsync(t => !t.IsDirectMessage);
        var directCount = await dbContext.ChatThreads.AsNoTracking().CountAsync(t => t.IsDirectMessage);

        var threadsQuery = dbContext.ChatThreads
            .AsNoTracking()
            .Include(t => t.OwnerUser)
            .AsQueryable();

        if (normalizedKind == "group")
        {
            threadsQuery = threadsQuery.Where(t => !t.IsDirectMessage);
        }
        else if (normalizedKind == "direct")
        {
            threadsQuery = threadsQuery.Where(t => t.IsDirectMessage);
        }

        var trimmedQuery = query?.Trim();
        if (!string.IsNullOrEmpty(trimmedQuery))
        {
            if (int.TryParse(trimmedQuery, out var numericId))
            {
                threadsQuery = threadsQuery.Where(t => t.Id == numericId || t.Name.Contains(trimmedQuery));
            }
            else
            {
                threadsQuery = threadsQuery.Where(t => t.Name.Contains(trimmedQuery));
            }
        }

        var filteredCount = await threadsQuery.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(filteredCount / (double)PageSize));
        var currentPage = Math.Clamp(page, 1, totalPages);

        var threads = await threadsQuery
            .OrderByDescending(t => t.CreateTime)
            .Skip((currentPage - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync();

        var threadIds = threads.Select(t => t.Id).ToList();
        var memberCounts = threadIds.Count == 0
            ? new Dictionary<int, int>()
            : await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => threadIds.Contains(r.ThreadId))
                .GroupBy(r => r.ThreadId)
                .Select(g => new { ThreadId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ThreadId, x => x.Count);

        // Metadata-only governance: resolve from write-behind overlay, hot cache, or SQL columns without touching cold files.
        var items = threads.Select(t =>
        {
            var head = threadHeadBuffer.TryResolveHeadWithoutDisk(t, messageStorage);
            return new ThreadItemViewModel
            {
                Id = t.Id,
                Name = t.Name,
                IconFilePath = t.IconFilePath,
                IsDirectMessage = t.IsDirectMessage,
                OwnerDisplayName = t.OwnerUser?.DisplayName,
                OwnerEmail = t.OwnerUser?.Email,
                MemberCount = memberCounts.GetValueOrDefault(t.Id, 0),
                MessageCount = head?.TotalCount,
                LastMessageTime = head?.LastMessage?.SendTime,
                AllowDirectJoinWithoutInvitation = t.AllowDirectJoinWithoutInvitation,
                AllowSearchByName = t.AllowSearchByName,
                AllowMemberSoftInvitation = t.AllowMemberSoftInvitation,
                AllowMembersSendMessages = t.AllowMembersSendMessages,
                AllowMembersEnlistAllMembers = t.AllowMembersEnlistAllMembers,
                CreateTime = t.CreateTime
            };
        }).ToList();

        return this.StackView(new IndexViewModel
        {
            Query = trimmedQuery,
            Kind = normalizedKind,
            TotalCount = groupCount + directCount,
            GroupCount = groupCount,
            DirectCount = directCount,
            FilteredCount = filteredCount,
            CurrentPage = currentPage,
            TotalPages = totalPages,
            Threads = items
        });
    }

    public async Task<IActionResult> Details(int id, int page = 1)
    {
        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .Include(t => t.OwnerUser)
            .FirstOrDefaultAsync(t => t.Id == id);
        if (thread == null)
        {
            return NotFound();
        }

        // Metadata-only governance: expose count and last activity timestamp only, never message contents.
        var head = threadHeadBuffer.ResolveThreadHead(thread, messageStorage);
        var relatedReportsCount = await dbContext.Reports
            .AsNoTracking()
            .CountAsync(r => r.TargetThreadId == thread.Id);

        var totalMembers = await dbContext.UserThreadRelations
            .AsNoTracking()
            .CountAsync(r => r.ThreadId == id);
        var membersTotalPages = Math.Max(1, (int)Math.Ceiling(totalMembers / (double)MembersPageSize));
        var membersCurrentPage = Math.Clamp(page, 1, membersTotalPages);
        var ownerUserId = thread.OwnerUserId;

        var members = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == id)
            .OrderByDescending(m => m.UserId == ownerUserId)
            .ThenByDescending(m => m.UserThreadRole)
            .ThenBy(m => m.JoinTime)
            .ThenBy(m => m.UserId)
            .Skip((membersCurrentPage - 1) * MembersPageSize)
            .Take(MembersPageSize)
            .Select(m => new ThreadMemberRow
            {
                UserId = m.UserId,
                DisplayName = m.User.DisplayName,
                UserName = m.User.UserName ?? string.Empty,
                Email = m.User.Email ?? string.Empty,
                AvatarRelativePath = m.User.AvatarRelativePath,
                Role = m.UserThreadRole,
                IsOwner = m.UserId == ownerUserId,
                Banned = m.Banned,
                JoinTime = m.JoinTime
            })
            .ToListAsync();

        return this.StackView(new DetailsViewModel
        {
            Thread = thread,
            MemberCount = totalMembers,
            MembersCurrentPage = membersCurrentPage,
            MembersTotalPages = membersTotalPages,
            MessageCount = head.TotalCount,
            LastMessageTime = head.LastMessage?.SendTime,
            Members = members,
            RelatedReportsCount = relatedReportsCount
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePolicies(
        int id,
        bool allowDirectJoinWithoutInvitation,
        bool allowSearchByName,
        bool allowMemberSoftInvitation,
        bool allowMembersSendMessages,
        bool allowMembersEnlistAllMembers)
    {
        var thread = await dbContext.ChatThreads.FirstOrDefaultAsync(t => t.Id == id);
        if (thread == null)
        {
            return NotFound();
        }

        if (!thread.IsDirectMessage)
        {
            thread.AllowDirectJoinWithoutInvitation = allowDirectJoinWithoutInvitation;
            thread.AllowSearchByName = allowSearchByName;
            thread.AllowMemberSoftInvitation = allowMemberSoftInvitation;
            thread.AllowMembersSendMessages = allowMembersSendMessages;
            thread.AllowMembersEnlistAllMembers = allowMembersEnlistAllMembers;
            await dbContext.SaveChangesAsync();
            memberCache.Invalidate(id);
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Dissolve(int id)
    {
        var thread = await dbContext.ChatThreads.FirstOrDefaultAsync(t => t.Id == id);
        if (thread == null)
        {
            return NotFound();
        }

        var hasLegalHold = await dbContext.Reports
            .AsNoTracking()
            .AnyAsync(r => r.TargetThreadId == id && r.LegalHold);
        if (hasLegalHold)
        {
            TempData["ErrorMessage"] = localizer["Cannot dissolve this thread while an active Legal Hold is attached. Quarantine evidence and release the Legal Hold on the Reports page first."].Value;
            return RedirectToAction(nameof(Details), new { id });
        }

        var memberUserIds = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == id)
            .Select(r => r.UserId)
            .ToListAsync();

        dbContext.ChatThreads.Remove(thread);
        await dbContext.SaveChangesAsync();

        // Broadcast ThreadDissolved and clean up Vault/chat/{id} (never touches Vault/legal-hold/).
        await threadLifecycle.OnThreadDissolvedAsync(id, memberUserIds);

        return RedirectToAction(nameof(Index));
    }
}

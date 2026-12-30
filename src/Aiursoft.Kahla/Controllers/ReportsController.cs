using System.Security.Claims;
using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Models.ReportsViewModels;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.Moderation;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers;

[Authorize(Policy = AppPermissionNames.CanModerateReports)]
[LimitPerMin]
public class ReportsController(
    TemplateDbContext dbContext,
    EvidenceHoldService evidenceHoldService) : Controller
{
    public const int PageSize = 50;

    [RenderInNavBar(
        NavGroupName = "Moderation",
        NavGroupOrder = 10,
        CascadedLinksGroupName = "Governance",
        CascadedLinksIcon = "shield-alert",
        CascadedLinksOrder = 1,
        LinkText = "Reports",
        LinkOrder = 1)]
    public async Task<IActionResult> Index(string filter = "pending", int page = 1)
    {
        var normalizedFilter = filter.Trim().ToLowerInvariant() switch
        {
            "resolved" => "resolved",
            "dismissed" => "dismissed",
            "all" => "all",
            _ => "pending"
        };

        var counts = await dbContext.Reports
            .AsNoTracking()
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();

        var pendingCount = counts.FirstOrDefault(c => c.Status == ReportStatus.Pending)?.Count ?? 0;
        var resolvedCount = counts.FirstOrDefault(c => c.Status == ReportStatus.Resolved)?.Count ?? 0;
        var dismissedCount = counts.FirstOrDefault(c => c.Status == ReportStatus.Dismissed)?.Count ?? 0;
        var totalCount = pendingCount + resolvedCount + dismissedCount;

        var filteredCount = normalizedFilter switch
        {
            "pending" => pendingCount,
            "resolved" => resolvedCount,
            "dismissed" => dismissedCount,
            _ => totalCount
        };
        var totalPages = Math.Max(1, (int)Math.Ceiling(filteredCount / (double)PageSize));
        var currentPage = Math.Clamp(page, 1, totalPages);

        var query = dbContext.Reports.AsNoTracking().AsQueryable();

        query = normalizedFilter switch
        {
            "pending" => query.Where(r => r.Status == ReportStatus.Pending),
            "resolved" => query.Where(r => r.Status == ReportStatus.Resolved),
            "dismissed" => query.Where(r => r.Status == ReportStatus.Dismissed),
            _ => query
        };

        var reports = await query
            .OrderByDescending(r => r.ReportTime)
            .ThenByDescending(r => r.Id)
            .Skip((currentPage - 1) * PageSize)
            .Take(PageSize)
            .Select(r => new ReportItemViewModel
            {
                Id = r.Id,
                TriggerId = r.TriggerId ?? r.TriggerUserIdSnapshot,
                TriggerDisplayName = r.Trigger != null ? r.Trigger.DisplayName : "Deleted User",
                TriggerEmail = r.Trigger != null ? (r.Trigger.Email ?? string.Empty) : r.TriggerUserIdSnapshot,
                TargetId = r.TargetId ?? r.TargetUserIdSnapshot,
                TargetDisplayName = r.Target != null ? r.Target.DisplayName : "Deleted User",
                TargetEmail = r.Target != null ? (r.Target.Email ?? string.Empty) : r.TargetUserIdSnapshot,
                TargetThreadId = r.TargetThreadId,
                TargetThreadName = r.TargetThread != null ? r.TargetThread.Name : null,
                TargetAttachmentPathSnapshot = r.TargetAttachmentPathSnapshot,
                Reason = r.Reason,
                Status = r.Status,
                LegalHold = r.LegalHold,
                ResolutionNotes = r.ResolutionNotes,
                ReportTime = r.ReportTime,
                RetentionUntilUtc = r.RetentionUntilUtc,
                EvidenceHoldIds = r.EvidenceHolds.Select(e => e.Id).ToList()
            })
            .ToListAsync();

        return this.StackView(new IndexViewModel
        {
            Filter = normalizedFilter,
            PendingCount = pendingCount,
            ResolvedCount = resolvedCount,
            DismissedCount = dismissedCount,
            TotalCount = totalCount,
            FilteredCount = filteredCount,
            CurrentPage = currentPage,
            TotalPages = totalPages,
            Reports = reports
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateStatus(
        int id,
        ReportStatus status,
        string filter = "pending",
        string? resolutionNotes = null,
        bool? legalHold = null)
    {
        if (!Enum.IsDefined(status))
        {
            return BadRequest();
        }

        var report = await dbContext.Reports.FirstOrDefaultAsync(r => r.Id == id);
        if (report == null)
        {
            return NotFound();
        }

        report.Status = status;
        if (resolutionNotes != null)
        {
            var trimmed = resolutionNotes.Trim();
            report.ResolutionNotes = trimmed.Length > 2000 ? trimmed[..2000] : trimmed;
        }

        if (legalHold.HasValue)
        {
            report.LegalHold = legalHold.Value;
        }

        await dbContext.SaveChangesAsync();
        return RedirectToAction(nameof(Index), new { filter });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> QuarantineEvidence(int id, bool legalHold = true, string filter = "pending")
    {
        var report = await dbContext.Reports.FirstOrDefaultAsync(r => r.Id == id);
        if (report == null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(report.TargetAttachmentPathSnapshot))
        {
            return BadRequest("This report does not reference a chat attachment.");
        }

        var moderatorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        await evidenceHoldService.QuarantineAttachmentAsync(
            report.Id,
            report.TargetAttachmentPathSnapshot,
            legalHold,
            moderatorId,
            HttpContext.RequestAborted);
        return RedirectToAction(nameof(Index), new { filter });
    }

    [HttpGet]
    public async Task<IActionResult> DownloadEvidence(int evidenceId)
    {
        var moderatorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown";
        var opened = await evidenceHoldService.OpenForModeratorAsync(evidenceId, moderatorId, HttpContext.RequestAborted);
        if (opened == null)
        {
            return NotFound();
        }

        return PhysicalFile(opened.Value.PhysicalPath, "application/octet-stream", opened.Value.DownloadFileName);
    }
}

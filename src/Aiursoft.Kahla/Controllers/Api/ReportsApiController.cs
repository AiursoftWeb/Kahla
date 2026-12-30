using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Moderation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin]
[Route("api/reports")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class ReportsApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    ModerationService moderationService,
    ILogger<ReportsApiController> logger) : ControllerBase
{
    public const int MaxPendingReportsPerUser = 20;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateReportRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        if (currentUserId == request.TargetUserId)
        {
            return this.Protocol(Code.InvalidInput, "You cannot report yourself.");
        }

        var pendingCount = await dbContext.Reports
            .AsNoTracking()
            .CountAsync(r => r.TriggerId == currentUserId && r.Status == ReportStatus.Pending);
        if (pendingCount >= MaxPendingReportsPerUser)
        {
            return this.Protocol(Code.TooManyRequests, "You have too many pending reports awaiting review.");
        }

        var duplicatePending = await dbContext.Reports
            .AsNoTracking()
            .AnyAsync(r =>
                r.TriggerId == currentUserId &&
                r.TargetId == request.TargetUserId &&
                r.TargetThreadId == request.TargetThreadId &&
                r.Status == ReportStatus.Pending);
        if (duplicatePending)
        {
            return this.Protocol(Code.NoActionTaken, "You already have a pending report for this target.");
        }

        var targetUserExists = await dbContext.Users.AnyAsync(u => u.Id == request.TargetUserId);
        if (!targetUserExists)
        {
            return this.Protocol(Code.NotFound, "Target user not found.");
        }

        if (request.TargetThreadId.HasValue)
        {
            // Require caller membership to prevent probing existence of arbitrary private thread IDs.
            var isThreadMember = await dbContext.UserThreadRelations
                .AsNoTracking()
                .AnyAsync(r => r.ThreadId == request.TargetThreadId.Value && r.UserId == currentUserId);
            if (!isThreadMember)
            {
                return this.Protocol(Code.NotFound, "Target thread not found.");
            }
        }

        string? normalizedAttachment = null;
        if (!string.IsNullOrWhiteSpace(request.TargetAttachmentPath))
        {
            var candidate = ChatStorageCleanupService.NormalizeScopedLogicalPath(request.TargetAttachmentPath);
            if (candidate != null &&
                request.TargetThreadId.HasValue &&
                candidate.StartsWith($"chat/{request.TargetThreadId.Value}/", StringComparison.Ordinal))
            {
                normalizedAttachment = candidate;
            }
        }

        var targetOidcSubHash = await moderationService.GetPrimaryOidcSubjectHashForUserAsync(
            request.TargetUserId,
            HttpContext.RequestAborted);
        var nowUtc = DateTime.UtcNow;

        var report = new Report
        {
            TriggerId = currentUserId,
            TargetId = request.TargetUserId,
            TriggerUserIdSnapshot = currentUserId,
            TargetUserIdSnapshot = request.TargetUserId,
            TargetOidcSubHashSnapshot = targetOidcSubHash,
            TargetThreadId = request.TargetThreadId,
            TargetMessageOffset = request.TargetMessageOffset,
            TargetAttachmentPathSnapshot = normalizedAttachment,
            Reason = request.Reason.Trim(),
            Status = ReportStatus.Pending,
            ReportTime = nowUtc,
            RetentionUntilUtc = nowUtc.AddDays(180)
        };
        dbContext.Reports.Add(report);
        await dbContext.SaveChangesAsync();

        logger.LogWarning(
            "[AbuseReportAlert] Report #{ReportId} filed by {TriggerId} against {TargetId} (thread={ThreadId}, offset={Offset}). Escalation contact: leadership@aiursoft.com",
            report.Id,
            currentUserId,
            request.TargetUserId,
            request.TargetThreadId,
            request.TargetMessageOffset);

        return this.Protocol(new AiurValue<int>(report.Id)
        {
            Code = Code.JobDone,
            Message = "Report submitted."
        });
    }

    [HttpGet("mine")]
    public async Task<IActionResult> Mine()
    {
        var currentUserId = userManager.GetUserId(User)!;
        var reports = await dbContext.Reports
            .AsNoTracking()
            .Where(r => r.TriggerId == currentUserId)
            .OrderByDescending(r => r.ReportTime)
            .Select(r => new ReportView
            {
                Id = r.Id,
                TargetUserId = r.TargetId ?? r.TargetUserIdSnapshot,
                TargetThreadId = r.TargetThreadId,
                Reason = r.Reason,
                Status = r.Status,
                ReportTime = r.ReportTime
            })
            .ToListAsync();

        return this.Protocol(new AiurCollection<ReportView>(reports)
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved your submitted reports."
        });
    }
}

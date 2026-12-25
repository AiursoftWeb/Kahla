using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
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
    UserManager<User> userManager) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateReportRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        if (currentUserId == request.TargetUserId)
        {
            return this.Protocol(Code.InvalidInput, "You cannot report yourself.");
        }

        var targetUserExists = await dbContext.Users.AnyAsync(u => u.Id == request.TargetUserId);
        if (!targetUserExists)
        {
            return this.Protocol(Code.NotFound, "Target user not found.");
        }

        if (request.TargetThreadId.HasValue)
        {
            var threadExists = await dbContext.ChatThreads.AnyAsync(t => t.Id == request.TargetThreadId.Value);
            if (!threadExists)
            {
                return this.Protocol(Code.NotFound, "Target thread not found.");
            }
        }

        var report = new Report
        {
            TriggerId = currentUserId,
            TargetId = request.TargetUserId,
            TargetThreadId = request.TargetThreadId,
            Reason = request.Reason.Trim(),
            Status = ReportStatus.Pending
        };
        dbContext.Reports.Add(report);
        await dbContext.SaveChangesAsync();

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
                TargetUserId = r.TargetId,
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

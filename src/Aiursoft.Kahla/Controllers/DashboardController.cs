using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Models.DashboardViewModels;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers;

[LimitPerMin]
public class DashboardController(
    TemplateDbContext dbContext,
    MessageStorageService messageStorage) : Controller
{
    private static readonly HashSet<string> AdminPermissionKeys = AppPermissions
        .GetAllPermissions()
        .Select(p => p.Key)
        .ToHashSet(StringComparer.Ordinal);

    [RenderInNavBar(
        NavGroupName = "Features",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Home",
        CascadedLinksIcon = "home",
        CascadedLinksOrder = 1,
        LinkText = "Index",
        LinkOrder = 1)]
    public async Task<IActionResult> Index()
    {
        var isAuthenticated = User.Identity?.IsAuthenticated == true;
        var hasAdminClaim = isAuthenticated && User.Claims.Any(c =>
            c.Type == AppPermissions.Type && AdminPermissionKeys.Contains(c.Value));

        if (!hasAdminClaim)
        {
            return this.StackView(new IndexViewModel());
        }

        var totalUsers = await dbContext.Users.AsNoTracking().CountAsync();
        var totalThreads = await dbContext.ChatThreads.AsNoTracking().CountAsync();
        var pendingReports = await dbContext.Reports.AsNoTracking().CountAsync(r => r.Status == ReportStatus.Pending);
        var activePartitions = messageStorage.GetExistingPartitionIds().Count;

        return this.StackView(new IndexViewModel
        {
            ShowAdminMetrics = true,
            TotalUsers = totalUsers,
            TotalThreads = totalThreads,
            PendingReports = pendingReports,
            ActiveArrayDbPartitions = activePartitions,
            CanModerateReports = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanModerateReports),
            CanManageThreads = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanManageThreads)
        });
    }
}

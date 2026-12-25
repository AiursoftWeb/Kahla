using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Aiursoft.Kahla.Controllers;

[Authorize]
[LimitPerMin]
[Route("api/session")]
[ApiController]
public class SessionApiController(
    UserManager<User> userManager,
    StorageService storageService,
    GlobalSettingsService globalSettingsService,
    IOptions<AppSettings> appSettings) : ControllerBase
{
    private static readonly HashSet<string> AdminPermissionKeys =
    [
        AppPermissionNames.CanReadUsers,
        AppPermissionNames.CanDeleteUsers,
        AppPermissionNames.CanAddUsers,
        AppPermissionNames.CanEditUsers,
        AppPermissionNames.CanReadRoles,
        AppPermissionNames.CanDeleteRoles,
        AppPermissionNames.CanAddRoles,
        AppPermissionNames.CanEditRoles,
        AppPermissionNames.CanAssignRoleToUser,
        AppPermissionNames.CanReadPermissions,
        AppPermissionNames.CanViewSystemContext,
        AppPermissionNames.CanRebootThisApp,
        AppPermissionNames.CanViewBackgroundJobs,
        AppPermissionNames.CanManageGlobalSettings
    ];

    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return Unauthorized();
        }

        var canAccessAdmin = User.Claims.Any(claim =>
            claim.Type == AppPermissions.Type &&
            AdminPermissionKeys.Contains(claim.Value));

        var projectName = await globalSettingsService.GetSettingValueAsync(SettingsMap.ProjectName);
        var avatarUrl = $"{storageService.RelativePathToInternetUrl(user.AvatarRelativePath, HttpContext)}?w=128&square=true";

        return Ok(new
        {
            id = user.Id,
            userName = user.UserName,
            displayName = user.DisplayName,
            email = user.Email,
            avatarUrl,
            canAccessAdmin,
            authProvider = appSettings.Value.AuthProvider,
            projectName
        });
    }
}

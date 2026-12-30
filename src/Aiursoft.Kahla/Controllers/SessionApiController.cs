using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Moderation;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Aiursoft.WebTools.OfficialPlugins;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.Kahla.Controllers;

[Authorize]
[LimitPerMin(180)]
[Route("api/session")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class SessionApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    StorageService storageService,
    GlobalSettingsService globalSettingsService,
    UserDisplayCacheService userDisplayCache,
    UserBanCacheService userBanCache,
    KahlaRealtimeHub realtimeHub,
    IAntiforgery antiforgery,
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
        AppPermissionNames.CanManageGlobalSettings,
        AppPermissionNames.CanModerateReports,
        AppPermissionNames.CanManageThreads
    ];

    private static readonly object[] SupportedCulturesPayload = LocalizationPlugin.SupportedCultures
        .Select(c => (object)new { code = c.Key, name = c.Value })
        .ToArray();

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
        var culture = CultureInfo.CurrentUICulture.Name;
        if (!LocalizationPlugin.SupportedCultures.ContainsKey(culture))
        {
            culture = "en-US";
        }

        var csrfToken = antiforgery.GetAndStoreTokens(HttpContext).RequestToken ?? string.Empty;

        return Ok(new
        {
            id = user.Id,
            userName = user.UserName,
            displayName = user.DisplayName,
            email = user.Email,
            bio = user.Bio,
            avatarUrl,
            canAccessAdmin,
            authProvider = appSettings.Value.AuthProvider,
            projectName,
            culture,
            csrfToken,
            acceptedLegalTermsVersion = user.AcceptedLegalTermsVersion,
            requiredLegalTermsVersion = Entities.User.CurrentLegalTermsVersion,
            supportedCultures = SupportedCulturesPayload
        });
    }

    [HttpPost("accept-legal-terms")]
    public async Task<IActionResult> AcceptLegalTerms([FromBody] AcceptLegalTermsRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return Unauthorized();
        }

        if (!request.ConfirmedAge18AndTerms)
        {
            return this.Protocol(Code.InvalidInput, "You must confirm that you are at least 18 years old and agree to the legal terms.");
        }

        if (!string.Equals(request.Version.Trim(), Entities.User.CurrentLegalTermsVersion, StringComparison.Ordinal))
        {
            return this.Protocol(Code.InvalidInput, "The legal terms version is out of date. Please reload and try again.");
        }

        user.AcceptedLegalTermsAtUtc = DateTime.UtcNow;
        user.AcceptedLegalTermsVersion = Entities.User.CurrentLegalTermsVersion;
        await userManager.UpdateAsync(user);
        userBanCache.Invalidate(user.Id);
        return this.Protocol(Code.JobDone, "Legal terms accepted.");
    }

    [HttpGet("preferences")]
    public async Task<IActionResult> GetPreferences()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return Unauthorized();
        }

        return this.Protocol(new UserPreferencesView
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved chat preferences.",
            Bio = user.Bio,
            ThemeId = user.ThemeId,
            AllowHardInvitation = user.AllowHardInvitation,
            AllowSearchByName = user.AllowSearchByName,
            EnableEmailNotification = user.EnableEmailNotification,
            EnableEnterToSendMessage = user.EnableEnterToSendMessage,
            EnableHideMyOnlineStatus = user.EnableHideMyOnlineStatus
        });
    }

    [HttpPut("preferences")]
    public async Task<IActionResult> UpdatePreferences([FromBody] UpdateChatPreferencesRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return Unauthorized();
        }

        if (request.Bio != null) user.Bio = request.Bio.Trim();
        if (request.AvatarRelativePath != null)
        {
            var normalizedAvatar = ChatStorageCleanupService.NormalizeScopedLogicalPath(request.AvatarRelativePath);
            if (normalizedAvatar == null ||
                (normalizedAvatar != Entities.User.DefaultAvatarPath &&
                 !normalizedAvatar.StartsWith($"avatar/{user.Id}/", StringComparison.Ordinal)))
            {
                return this.Protocol(Code.InvalidInput, "Avatar path must belong to your own avatar folder.");
            }

            if (normalizedAvatar != Entities.User.DefaultAvatarPath &&
                !System.IO.File.Exists(storageService.GetFilePhysicalPath(normalizedAvatar, isVault: false)))
            {
                return this.Protocol(Code.NotFound, "Uploaded avatar file was not found.");
            }

            user.AvatarRelativePath = normalizedAvatar;
        }
        var oldHideOnline = user.EnableHideMyOnlineStatus;
        if (request.ThemeId.HasValue) user.ThemeId = request.ThemeId.Value;
        if (request.AllowHardInvitation.HasValue) user.AllowHardInvitation = request.AllowHardInvitation.Value;
        if (request.AllowSearchByName.HasValue) user.AllowSearchByName = request.AllowSearchByName.Value;
        if (request.EnableEmailNotification.HasValue) user.EnableEmailNotification = request.EnableEmailNotification.Value;
        if (request.EnableEnterToSendMessage.HasValue) user.EnableEnterToSendMessage = request.EnableEnterToSendMessage.Value;
        if (request.EnableHideMyOnlineStatus.HasValue) user.EnableHideMyOnlineStatus = request.EnableHideMyOnlineStatus.Value;

        await userManager.UpdateAsync(user);
        if (request.AvatarRelativePath != null)
        {
            userDisplayCache.Invalidate(user.Id);
        }

        if (request.EnableHideMyOnlineStatus.HasValue && oldHideOnline != user.EnableHideMyOnlineStatus)
        {
            var newVisible = realtimeHub.SetUserHideOnlineStatus(user.Id, user.EnableHideMyOnlineStatus);
            if (newVisible.HasValue)
            {
                var dmThreadIds = dbContext.UserThreadRelations
                    .AsNoTracking()
                    .Where(r => r.UserId == user.Id && r.Thread.IsDirectMessage)
                    .Select(r => r.ThreadId);
                var blockedPeerIds = (await dbContext.BlockRecords
                    .AsNoTracking()
                    .Where(b => b.CreatorId == user.Id || b.TargetId == user.Id)
                    .Select(b => b.CreatorId == user.Id ? b.TargetId : b.CreatorId)
                    .Distinct()
                    .ToListAsync()).ToHashSet(StringComparer.Ordinal);
                var peerIds = (await dbContext.UserThreadRelations
                    .AsNoTracking()
                    .Where(r => r.UserId != user.Id && dmThreadIds.Contains(r.ThreadId))
                    .Select(r => r.UserId)
                    .Distinct()
                    .ToListAsync())
                    .Where(id => !blockedPeerIds.Contains(id))
                    .ToList();
                if (peerIds.Count > 0)
                {
                    await realtimeHub.BroadcastPresenceAsync(peerIds, user.Id, newVisible.Value);
                }
            }
        }

        return this.Protocol(Code.JobDone, "Chat preferences updated.");
    }
}

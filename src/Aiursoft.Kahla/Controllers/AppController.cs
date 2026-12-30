using System.Globalization;
using System.Security.Claims;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Models.AppViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Aiursoft.WebTools.OfficialPlugins;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.Kahla.Controllers;

[Authorize]
[LimitPerMin]
public class AppController(
    AppShellAssetService shellAssetService,
    GlobalSettingsService globalSettingsService,
    IAntiforgery antiforgery) : Controller
{
    [HttpGet]
    [Route("app")]
    [RenderInNavBar(
        NavGroupName = "Features",
        NavGroupOrder = 0,
        CascadedLinksGroupName = "Kahla",
        CascadedLinksIcon = "message-circle",
        CascadedLinksOrder = 0,
        LinkText = "Open Kahla",
        LinkOrder = 1)]
    public async Task<IActionResult> Index()
    {
        var assets = shellAssetService.TryGetAssets();
        if (assets == null)
        {
            return NotFound("Kahla consumer frontend assets are missing.");
        }

        var projectName = await globalSettingsService.GetSettingValueAsync(SettingsMap.ProjectName);
        if (string.IsNullOrWhiteSpace(projectName))
        {
            projectName = "Aiursoft Kahla";
        }

        var currentCulture = CultureInfo.CurrentUICulture.Name;
        if (!LocalizationPlugin.SupportedCultures.ContainsKey(currentCulture))
        {
            currentCulture = "en-US";
        }

        var isRightToLeft = CultureInfo.GetCultureInfo(currentCulture).TextInfo.IsRightToLeft;

        var antiforgeryTokens = antiforgery.GetAndStoreTokens(HttpContext);
        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

        var inlineScriptHashes = assets.InlineScriptCspHashes.Count > 0
            ? " " + string.Join(' ', assets.InlineScriptCspHashes)
            : string.Empty;
        Response.Headers["Content-Security-Policy"] =
            $"default-src 'self'; script-src 'self'{inlineScriptHashes}; style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' data: blob:; media-src 'self' blob:; font-src 'self' data:; " +
            "connect-src 'self' ws: wss:; worker-src 'self'; object-src 'none'; " +
            "base-uri 'self'; frame-ancestors 'self'";
        Response.Headers["Cache-Control"] = "no-cache";
        Response.Headers.Vary = "Cookie, Accept-Language";

        return View(new AppShellViewModel
        {
            HeadAssetsHtml = assets.HeadAssetsHtml,
            BodyAssetsHtml = assets.BodyAssetsHtml,
            ProjectName = projectName,
            CurrentCulture = currentCulture,
            IsRightToLeft = isRightToLeft,
            CurrentUserId = currentUserId,
            AntiforgeryToken = antiforgeryTokens.RequestToken ?? string.Empty
        });
    }

    [HttpGet]
    [Route("app/share-target")]
    public IActionResult ShareTarget(
        [FromQuery] string? title,
        [FromQuery] string? text,
        [FromQuery] string? url)
    {
        var queryParts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(title))
        {
            queryParts.Add($"title={Uri.EscapeDataString(title.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            queryParts.Add($"text={Uri.EscapeDataString(text.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            queryParts.Add($"url={Uri.EscapeDataString(url.Trim())}");
        }

        var query = queryParts.Count > 0 ? "?" + string.Join("&", queryParts) : string.Empty;
        return Redirect($"/app#/share{query}");
    }

    [HttpGet]
    [Route("app/invite")]
    public IActionResult Invite([FromQuery] string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return Redirect("/app#/discover");
        }

        return Redirect($"/app#/invite?token={Uri.EscapeDataString(token.Trim())}");
    }
}

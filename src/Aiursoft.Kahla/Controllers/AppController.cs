using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.Kahla.Controllers;

[Authorize]
[LimitPerMin]
public class AppController(IWebHostEnvironment environment) : Controller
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
    public IActionResult Index()
    {
        var webRoot = environment.WebRootPath;
        var indexPath = !string.IsNullOrWhiteSpace(webRoot)
            ? Path.Combine(webRoot, "app", "index.html")
            : Path.Combine(environment.ContentRootPath, "wwwroot", "app", "index.html");

        if (!System.IO.File.Exists(indexPath))
        {
            return NotFound("Kahla consumer frontend assets are missing.");
        }

        Response.Headers["Cache-Control"] = "no-cache";
        return PhysicalFile(indexPath, "text/html; charset=utf-8");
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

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
}

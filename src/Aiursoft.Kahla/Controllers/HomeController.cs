using Aiursoft.UiStack.Layout;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Aiursoft.Kahla.Controllers;

[AllowAnonymous]
[LimitPerMin]
public class HomeController(IStringLocalizer<HomeController> localizer) : Controller
{
    private const string StrictPublicPageCsp =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'self'";

    [HttpGet]
    public IActionResult Index()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return Redirect("/app");
        }

        Response.Headers["Content-Security-Policy"] = StrictPublicPageCsp;
        return View(new UiStackLayoutViewModel
        {
            PageTitle = localizer["Aiursoft Kahla"]
        });
    }
}

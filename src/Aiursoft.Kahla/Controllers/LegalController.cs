using Aiursoft.UiStack.Layout;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Aiursoft.Kahla.Controllers;

[AllowAnonymous]
[LimitPerMin]
public class LegalController(IStringLocalizer<LegalController> localizer) : Controller
{
    private const string StrictLegalPageCsp =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'self'";

    [HttpGet("/terms")]
    public IActionResult Terms()
    {
        Response.Headers["Content-Security-Policy"] = StrictLegalPageCsp;
        return View(new UiStackLayoutViewModel
        {
            PageTitle = localizer["Kahla Terms of Service"]
        });
    }

    [HttpGet("/aup")]
    public IActionResult Aup()
    {
        Response.Headers["Content-Security-Policy"] = StrictLegalPageCsp;
        return View(new UiStackLayoutViewModel
        {
            PageTitle = localizer["Kahla Acceptable Use Policy & Safety Notice"]
        });
    }

    [HttpGet("/privacy")]
    public IActionResult Privacy()
    {
        Response.Headers["Content-Security-Policy"] = StrictLegalPageCsp;
        return View(new UiStackLayoutViewModel
        {
            PageTitle = localizer["Kahla Privacy Notice"]
        });
    }
}

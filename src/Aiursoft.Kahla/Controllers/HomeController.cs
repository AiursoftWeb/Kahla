using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Models.AccountViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Aiursoft.Kahla.Controllers;

[LimitPerMin]
public class HomeController(
    IOptions<AppSettings> appSettings,
    SignInManager<User> signInManager) : Controller
{
    private readonly AppSettings _appSettings = appSettings.Value;

    public IActionResult Index()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return Redirect("/app");
        }

        if (_appSettings.OIDCEnabled)
        {
            var provider = OpenIdConnectDefaults.AuthenticationScheme;
            var redirectUrl = Url.Action(nameof(AccountController.ExternalLoginCallback), "Account", new { returnUrl = "/app" });
            var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
            return new ChallengeResult(provider, properties);
        }

        ViewData["ReturnUrl"] = "/app";
        return this.SimpleView(new LoginViewModel());
    }
}

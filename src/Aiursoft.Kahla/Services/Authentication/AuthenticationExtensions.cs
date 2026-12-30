using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services.Moderation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Aiursoft.Kahla.Services.Authentication;

[ExcludeFromCodeCoverage]
public static class AuthenticationExtensions
{
    public static IServiceCollection AddTemplateAuth(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var appSettings = configuration.GetSection("AppSettings").Get<AppSettings>()!;
        services.AddIdentity<User, IdentityRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                if (appSettings.LocalEnabled && appSettings.Local.AllowWeakPassword)
                {
                    options.Password.RequireNonAlphanumeric = false;
                    options.Password.RequireDigit = false;
                    options.Password.RequiredLength = 6;
                    options.Password.RequiredUniqueChars = 0;
                    options.Password.RequireLowercase = false;
                    options.Password.RequireUppercase = false;
                }
                else
                {
                    options.Password.RequireNonAlphanumeric = true;
                    options.Password.RequireDigit = true;
                    options.Password.RequiredLength = 8;
                    options.Password.RequiredUniqueChars = 1;
                    options.Password.RequireLowercase = true;
                    options.Password.RequireUppercase = true;
                }
            })
            .AddEntityFrameworkStores<TemplateDbContext>()
            .AddDefaultTokenProviders();

        services.AddScoped<IUserClaimsPrincipalFactory<User>, UserClaimsPrincipalFactory>();

        var authBuilder = services.AddAuthentication(options =>
        {
            options.DefaultScheme = IdentityConstants.ApplicationScheme;
            options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
        });

        services.ConfigureApplicationCookie(options =>
        {
            options.LoginPath = "/Account/Login";
            options.LogoutPath = "/Account/Logoff";
            options.AccessDeniedPath = "/Error/Code403";
            options.Events.OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                }

                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }

                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal = async context =>
            {
                var userId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (string.IsNullOrEmpty(userId))
                {
                    return;
                }

                var banCache = context.HttpContext.RequestServices.GetRequiredService<UserBanCacheService>();
                var dbContext = context.HttpContext.RequestServices.GetRequiredService<TemplateDbContext>();
                if (await banCache.IsUserBannedOrMissingAsync(userId, dbContext, context.HttpContext.RequestAborted))
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                }
            };
        });

        if (appSettings.OIDCEnabled)
        {
            authBuilder.AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.Authority = appSettings.OIDC.Authority;
                options.ClientId = appSettings.OIDC.ClientId;
                options.ClientSecret = appSettings.OIDC.ClientSecret;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.SignInScheme = IdentityConstants.ExternalScheme;

                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.Scope.Add("email");

                // Do not persist upstream OIDC tokens in Identity.External cookies; they are not consumed
                // by the app and can bloat external auth cookies past HTTP header size limits (431).
                options.SaveTokens = false;
                options.GetClaimsFromUserInfoEndpoint = true;
                options.MapInboundClaims = false;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    NameClaimType = appSettings.OIDC.UsernamePropertyName,
                    RoleClaimType = appSettings.OIDC.RolePropertyName
                };

                options.Events = new OpenIdConnectEvents
                {
                    OnTokenValidated = SyncOidcContext,
                    OnRemoteFailure = HandleRemoteFailure
                };
            });
        }

        services.AddAuthorization(options =>
        {
            foreach (var permission in AppPermissions.GetAllPermissions())
            {
                options.AddPolicy(
                    name: permission.Key,
                    policy => policy.RequireClaim(AppPermissions.Type, permission.Key));
            }
        });
        return services;
    }

    /// <summary>
    /// Reject invalid callbacks and recover from expected OIDC login failures.
    /// </summary>
    private static async Task HandleRemoteFailure(RemoteFailureContext context)
    {
        var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Startup>>();

        // Explicit authentication rejections include missing/invalid state and expired correlation cookies.
        // Failures with an inner exception retain the normal server-error path.
        if (context.Failure is AuthenticationFailureException { InnerException: null })
        {
            logger.LogWarning("Rejected an invalid or expired OIDC callback.");
            context.HandleResponse();
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }
        else if (context.Failure is OpenIdConnectProtocolException &&
                 context.Failure.Data["error"] is "invalid_grant" or "access_denied" or
                     "login_required" or "interaction_required" or "consent_required")
        {
            logger.LogWarning("OIDC login could not be completed. Initiating cleanup and redirect.");

            // 1. Mark the exception as handled to prevent the yellow screen of death
            context.HandleResponse();

            // 2. Force cleanup of local cookies
            // Clear External Scheme (temporary cookie used by OIDC middleware)
            await context.HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            // Clear Application Scheme (to prevent stale login state)
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);

            // 3. Redirect back to login page to let user retry with a fresh request
            context.Response.Redirect("/Account/Login");
        }
        // Unexpected failures propagate to the exception middleware; do not log them twice here.
    }

    private static async Task SyncOidcContext(TokenValidatedContext context)
    {
        var accountSynchronizer = context.HttpContext.RequestServices.GetRequiredService<OidcAccountSynchronizer>();
        var appSettings = context.HttpContext.RequestServices.GetRequiredService<IOptions<AppSettings>>().Value;
        var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Startup>>();
        var principal = context.Principal!;

        var username = principal.FindFirst(appSettings.OIDC.UsernamePropertyName)?.Value;
        var displayName = principal.FindFirst(appSettings.OIDC.UserDisplayNamePropertyName)?.Value;
        var email = principal.FindFirst(appSettings.OIDC.EmailPropertyName)?.Value;
        var providerKey = principal.FindFirst(appSettings.OIDC.UserIdentityPropertyName)?.Value;
        logger.LogInformation(
            "User '{Username}' from OIDC with email '{Email}' is trying to log in. Provider key: '{ProviderKey}'",
            username, email, providerKey);

        if (
            string.IsNullOrEmpty(username) ||
            string.IsNullOrEmpty(email) ||
            string.IsNullOrEmpty(providerKey))
        {
            context.Fail(new InvalidOperationException("Could not find the required username, email, or sub claim in the OIDC token."));
            return;
        }

        var oidcRoles = principal.FindAll(appSettings.OIDC.RolePropertyName).Select(c => c.Value).ToHashSet();
        if (!string.IsNullOrWhiteSpace(appSettings.DefaultRole))
        {
            logger.LogInformation("Add the default role '{Role}' to the user.", appSettings.DefaultRole);
            oidcRoles.Add(appSettings.DefaultRole);
        }

        var syncResult = await accountSynchronizer.SynchronizeAsync(new OidcUserProfile(
            LoginProvider: context.Scheme.Name,
            ProviderKey: providerKey,
            UserName: username,
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? username : displayName,
            Email: email,
            Roles: oidcRoles));
        if (!syncResult.Succeeded)
        {
            var errors = string.Join(", ", syncResult.Errors.Select(error => error.Description));
            context.Fail(new InvalidOperationException($"Failed to synchronize the OIDC account: {errors}"));
        }
    }
}

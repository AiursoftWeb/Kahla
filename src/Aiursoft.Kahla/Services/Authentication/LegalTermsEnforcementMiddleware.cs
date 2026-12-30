using System.Security.Claims;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services.Moderation;
using Microsoft.AspNetCore.Diagnostics;

namespace Aiursoft.Kahla.Services.Authentication;

/// <summary>
/// Enforces server-side 18+ eligibility and current legal terms acceptance across all
/// authenticated Kahla business API and WebSocket endpoints (/api/*), while allowing
/// session bootstrap (GET /api/session/me) and consent submission (POST /api/session/accept-legal-terms).
/// </summary>
public class LegalTermsEnforcementMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        UserBanCacheService userBanCache,
        TemplateDbContext dbContext)
    {
        if (context.User.Identity?.IsAuthenticated == true &&
            context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
            !IsAllowedWithoutLegalAcceptance(context.Request))
        {
            var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId) ||
                !await userBanCache.HasAcceptedCurrentLegalTermsAsync(userId, dbContext, context.RequestAborted))
            {
                var statusCodePages = context.Features.Get<IStatusCodePagesFeature>();
                if (statusCodePages != null)
                {
                    statusCodePages.Enabled = false;
                }

                context.Response.StatusCode = StatusCodes.Status451UnavailableForLegalReasons;
                await context.Response.WriteAsJsonAsync(new
                {
                    code = StatusCodes.Status451UnavailableForLegalReasons,
                    error = "LEGAL_TERMS_NOT_ACCEPTED",
                    message = "You must confirm that you are at least 18 years old and accept the current Kahla legal terms before using this API.",
                    requiredLegalTermsVersion = User.CurrentLegalTermsVersion
                }, context.RequestAborted);
                return;
            }
        }

        await next(context);
    }

    private static bool IsAllowedWithoutLegalAcceptance(HttpRequest request)
    {
        var path = (request.Path.Value ?? string.Empty).TrimEnd('/');
        if (HttpMethods.IsGet(request.Method) &&
            path.Equals("/api/session/me", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (HttpMethods.IsPost(request.Method) &&
            path.Equals("/api/session/accept-legal-terms", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }
}

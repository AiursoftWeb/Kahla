using Aiursoft.AiurObserver;
using Aiursoft.AiurObserver.WebSocket.Server;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin(60)]
[Route("api/ws")]
[ApiController]
public class WebSocketApiController(
    UserManager<User> userManager,
    KahlaRealtimeHub realtimeHub,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<WebSocketApiController> logger) : ControllerBase
{
    private const int MaxInboundFrameChars = 64 * 1024;
    private const int MaxInboundFrameBytes = 256 * 1024;

    [HttpGet]
    public async Task Connect()
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest)
        {
            HttpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!IsAllowedWebSocketOrigin(HttpContext.Request))
        {
            logger.LogWarning(
                "Rejected cross-origin WebSocket upgrade from Origin '{Origin}' (Scheme='{Scheme}', Host='{Host}', X-Forwarded-Proto='{ForwardedProto}', X-Forwarded-Host='{ForwardedHost}').",
                Request.Headers.Origin.ToString(),
                Request.Scheme,
                Request.Host.Value,
                Request.Headers["X-Forwarded-Proto"].ToString(),
                Request.Headers["X-Forwarded-Host"].ToString());
            HttpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var currentUserId = userManager.GetUserId(User)!;
        var currentUser = await userManager.FindByIdAsync(currentUserId);
        if (currentUser == null)
        {
            HttpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (currentUser.IsCurrentlyBanned(DateTime.UtcNow))
        {
            HttpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (realtimeHub.GetActiveSessionCount(currentUserId) >= KahlaRealtimeHub.MaxSessionsPerUser)
        {
            HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }

        var socket = await HttpContext.AcceptWebSocketClient();
        var registration = realtimeHub.TryRegisterSession(
            currentUserId,
            socket,
            currentUser.DisplayName,
            currentUser.EnableHideMyOnlineStatus);
        if (registration == null)
        {
            await socket.Close();
            return;
        }

        var (session, transitionedOnline) = registration.Value;
        Task onlineBroadcastTask = Task.CompletedTask;
        try
        {
            using var inboundSubscription = socket.Subscribe(rawFrame => HandleClientFrameAsync(session, rawFrame, HttpContext));
            if (transitionedOnline)
            {
                onlineBroadcastTask = BroadcastPresenceToDmPeersAsync(currentUserId, isOnline: true);
            }

            await socket.Listen(MaxInboundFrameBytes, HttpContext.RequestAborted);
        }
        finally
        {
            await session.DisposeAsync();
            if (session.TransitionedVisibleOffline)
            {
                await onlineBroadcastTask;
                await BroadcastPresenceToDmPeersAsync(currentUserId, isOnline: false);
            }
        }
    }

    // COE WARNING — NEVER use HostString.FromUriComponent(Uri) for same-origin comparisons:
    // On .NET 10, HostString.FromUriComponent(new Uri("https://kahla.aiursoft.com")) appends explicit
    // ":443" (and ":80" for http), which fails equality against Request.Host ("kahla.aiursoft.com")
    // and breaks every production WebSocket upgrade behind Cloudflare/Caddy with HTTP 403.
    // Always compare exact Host, normalized default ports (443/80), and non-downgradeable Scheme / X-Forwarded-Proto,
    // and maintain the default-port (443/80) and reverse-proxy matrix tests in KahlaWave1SecurityAndLegalTests.
    public static bool IsAllowedWebSocketOrigin(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Origin", out var originValues))
        {
            // Non-browser WebSocket clients (e.g. native SDK/CLI) may omit Origin.
            return true;
        }

        var rawOrigin = originValues.ToString().Trim();
        if (string.IsNullOrEmpty(rawOrigin))
        {
            return true;
        }

        if (!Uri.TryCreate(rawOrigin, UriKind.Absolute, out var originUri))
        {
            return false;
        }

        var originIsHttps = string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var originIsHttp = string.Equals(originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!originIsHttps && !originIsHttp)
        {
            return false;
        }

        if (!request.Host.HasValue ||
            !string.Equals(originUri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var requestIsSecure = IsRequestSecure(request);
        if (originIsHttp && requestIsSecure)
        {
            // Never permit an insecure HTTP origin to upgrade a secure (HTTPS / reverse-proxied HTTPS) WebSocket.
            return false;
        }

        // Compare normalized ports (default 443 for https, 80 for http; omitted port equals default).
        var originPort = originUri.IsDefaultPort ? (int?)null : originUri.Port;
        var effectiveDefaultPort = (originIsHttps || requestIsSecure) ? 443 : 80;
        var requestPort = request.Host.Port is { } p && p != effectiveDefaultPort ? p : (int?)null;
        return originPort == requestPort;
    }

    private static bool IsRequestSecure(HttpRequest request)
    {
        if (string.Equals(request.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (request.Headers.TryGetValue("X-Forwarded-Proto", out var forwardedProto))
        {
            foreach (var rawValue in forwardedProto)
            {
                if (string.IsNullOrWhiteSpace(rawValue))
                {
                    continue;
                }

                foreach (var segment in rawValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (string.Equals(segment, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(segment, "wss", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private async Task BroadcastPresenceToDmPeersAsync(string userId, bool isOnline)
    {
        try
        {
            await using var scope = serviceScopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var dmThreadIds = dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => r.UserId == userId && r.Thread.IsDirectMessage)
                .Select(r => r.ThreadId);
            var blockedPeerIds = (await dbContext.BlockRecords
                .AsNoTracking()
                .Where(b => b.CreatorId == userId || b.TargetId == userId)
                .Select(b => b.CreatorId == userId ? b.TargetId : b.CreatorId)
                .Distinct()
                .ToListAsync(CancellationToken.None)).ToHashSet(StringComparer.Ordinal);
            var peerIds = (await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => r.UserId != userId && dmThreadIds.Contains(r.ThreadId))
                .Select(r => r.UserId)
                .Distinct()
                .ToListAsync(CancellationToken.None))
                .Where(id => !blockedPeerIds.Contains(id))
                .ToList();
            if (peerIds.Count > 0)
            {
                await realtimeHub.BroadcastPresenceAsync(peerIds, userId, isOnline);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to broadcast presence update for user {UserId}.", userId);
        }
    }

    private async Task HandleClientFrameAsync(
        KahlaWebSocketSession session,
        string rawFrame,
        HttpContext httpContext)
    {
        if (rawFrame.Length > MaxInboundFrameChars)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ErrorCode = nameof(Code.InvalidInput),
                Message = "WebSocket frame exceeds the 64 KB size limit."
            });
            return;
        }

        WsClientFrame? frame;
        try
        {
            frame = JsonConvert.DeserializeObject<WsClientFrame>(rawFrame, KahlaRealtimeHub.WireJsonSettings);
        }
        catch (JsonException)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ErrorCode = nameof(Code.InvalidInput),
                Message = "Malformed JSON WebSocket frame."
            });
            return;
        }

        if (frame == null || string.IsNullOrWhiteSpace(frame.Type))
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ErrorCode = nameof(Code.InvalidInput),
                Message = "Missing WebSocket frame type."
            });
            return;
        }

        var normalizedType = frame.Type.Trim().ToLowerInvariant();
        if (normalizedType != WsFrameTypes.Ping &&
            normalizedType != WsFrameTypes.Typing &&
            !session.TryConsumeFrameQuota(isPush: normalizedType == WsFrameTypes.Push))
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ThreadId = frame.ThreadId,
                ErrorCode = "TooManyRequests",
                Message = "WebSocket frame rate limit exceeded. Please slow down."
            });
            return;
        }

        try
        {
            switch (normalizedType)
            {
                case WsFrameTypes.Ping:
                    session.SendFrame(new WsServerFrame { Type = WsFrameTypes.Pong });
                    return;

                case WsFrameTypes.Unsubscribe:
                    realtimeHub.SetActiveThread(session, null);
                    session.SendFrame(new WsServerFrame { Type = WsFrameTypes.Unsubscribed });
                    return;

                case WsFrameTypes.Subscribe:
                    await HandleSubscribeAsync(session, frame, httpContext);
                    return;

                case WsFrameTypes.Push:
                    await HandlePushAsync(session, frame, httpContext);
                    return;

                case WsFrameTypes.MarkRead:
                    await HandleMarkReadAsync(session, frame, httpContext.RequestAborted);
                    return;

                case WsFrameTypes.Typing:
                    if (frame.ThreadId is > 0 &&
                        session.ActiveThreadId == frame.ThreadId.Value &&
                        session.TryConsumeTypingQuota())
                    {
                        await realtimeHub.BroadcastTypingAsync(frame.ThreadId.Value, session.UserId, session.DisplayName);
                    }

                    return;

                default:
                    session.SendFrame(new WsServerFrame
                    {
                        Type = WsFrameTypes.Error,
                        ErrorCode = nameof(Code.InvalidInput),
                        Message = $"Unsupported frame type '{frame.Type}'."
                    });
                    return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Unhandled error while processing WebSocket frame '{Type}' for user {UserId}.", frame.Type, session.UserId);
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ErrorCode = nameof(Code.UnknownError),
                Message = "An internal error occurred while processing the WebSocket command."
            });
        }
    }

    private async Task HandleSubscribeAsync(
        KahlaWebSocketSession session,
        WsClientFrame frame,
        HttpContext httpContext)
    {
        if (!frame.ThreadId.HasValue || frame.ThreadId.Value <= 0)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ErrorCode = nameof(Code.InvalidInput),
                Message = "A valid threadId is required to subscribe."
            });
            return;
        }

        var threadId = frame.ThreadId.Value;
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var messageService = scope.ServiceProvider.GetRequiredService<ChatMessageService>();
        var storageService = scope.ServiceProvider.GetRequiredService<MessageStorageService>();

        var (authCode, authMessage) = await messageService.VerifyMembershipAsync(
            session.UserId,
            threadId,
            httpContext.RequestAborted);
        if (authCode != Code.JobDone)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ThreadId = threadId,
                ErrorCode = authCode.ToString(),
                Message = authMessage
            });
            return;
        }

        // Subscribe BEFORE reading catch-up messages so no concurrent broadcast is missed in the gap.
        realtimeHub.SetActiveThread(session, threadId);

        if (frame.Take == 0)
        {
            var totalCount = storageService.GetCount(threadId);
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Subscribed,
                ThreadId = threadId,
                TotalCount = totalCount,
                StartOffset = totalCount,
                Messages = []
            });
            return;
        }

        var take = frame.Take ?? ChatMessageService.DefaultPageSize;
        var readResult = frame.Start.HasValue
            ? await messageService.GetMessagesAsync(session.UserId, threadId, frame.Start.Value, take, httpContext, httpContext.RequestAborted, skipMembershipCheck: true)
            : await messageService.GetTailMessagesAsync(session.UserId, threadId, take, httpContext, httpContext.RequestAborted, skipMembershipCheck: true);

        session.SendFrame(new WsServerFrame
        {
            Type = WsFrameTypes.Subscribed,
            ThreadId = threadId,
            TotalCount = readResult.TotalCount,
            StartOffset = readResult.StartOffset,
            Messages = readResult.Messages
        });
    }

    private async Task HandlePushAsync(
        KahlaWebSocketSession session,
        WsClientFrame frame,
        HttpContext httpContext)
    {
        if (!frame.ThreadId.HasValue || frame.ThreadId.Value <= 0)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ErrorCode = nameof(Code.InvalidInput),
                Message = "A valid threadId is required to push messages."
            });
            return;
        }

        var threadId = frame.ThreadId.Value;
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var messageService = scope.ServiceProvider.GetRequiredService<ChatMessageService>();
        var result = await messageService.SendMessagesAsync(
            session.UserId,
            threadId,
            frame.Commits,
            httpContext,
            httpContext.RequestAborted);

        if (result.Code != Code.JobDone)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ThreadId = threadId,
                ErrorCode = result.Code.ToString(),
                Message = result.Message
            });
            return;
        }

        // Reconcile the pushing socket directly when:
        // - no new commits were appended (pure duplicate retry), so no room broadcast occurred;
        // - the socket is viewing a different thread (background outbox flush);
        // - a mixed batch contained deduplicated commits alongside newly broadcast ones.
        if (result.NewlyAppendedCount == 0 || session.ActiveThreadId != threadId)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Messages,
                ThreadId = threadId,
                StartOffset = result.StartOffset,
                TotalCount = result.TotalCount,
                Messages = result.Messages
            });
        }
        else if (result.DeduplicatedMessages.Count > 0)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Messages,
                ThreadId = threadId,
                StartOffset = result.DeduplicatedMessages[0].Offset,
                TotalCount = result.TotalCount,
                Messages = result.DeduplicatedMessages
            });
        }
    }

    private async Task HandleMarkReadAsync(
        KahlaWebSocketSession session,
        WsClientFrame frame,
        CancellationToken cancellationToken)
    {
        if (!frame.ThreadId.HasValue || frame.ThreadId.Value <= 0)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ErrorCode = nameof(Code.InvalidInput),
                Message = "A valid threadId is required to mark messages read."
            });
            return;
        }

        var threadId = frame.ThreadId.Value;
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var messageService = scope.ServiceProvider.GetRequiredService<ChatMessageService>();
        var result = await messageService.MarkReadAsync(
            session.UserId,
            threadId,
            frame.ReadMessageIndex,
            cancellationToken);

        if (result.Code != Code.JobDone)
        {
            session.SendFrame(new WsServerFrame
            {
                Type = WsFrameTypes.Error,
                ThreadId = threadId,
                ErrorCode = result.Code.ToString(),
                Message = result.Message
            });
            return;
        }

        session.SendFrame(new WsServerFrame
        {
            Type = WsFrameTypes.ReadUpdated,
            ThreadId = threadId,
            ReadMessageIndex = result.ReadMessageIndex,
            TotalCount = result.TotalCount,
            UnreadCount = result.UnreadCount
        });
    }
}

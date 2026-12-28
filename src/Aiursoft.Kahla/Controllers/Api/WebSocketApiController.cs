using Aiursoft.AiurObserver;
using Aiursoft.AiurObserver.WebSocket.Server;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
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

        var currentUserId = userManager.GetUserId(User)!;
        var currentUser = await userManager.FindByIdAsync(currentUserId);
        if (currentUser == null)
        {
            HttpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var socket = await HttpContext.AcceptWebSocketClient();
        var (session, transitionedOnline) = realtimeHub.RegisterSession(
            currentUserId,
            socket,
            currentUser.DisplayName,
            currentUser.EnableHideMyOnlineStatus);
        try
        {
            if (transitionedOnline)
            {
                await BroadcastPresenceToDmPeersAsync(currentUserId, isOnline: true);
            }

            using var inboundSubscription = socket.Subscribe(rawFrame => HandleClientFrameAsync(session, rawFrame, HttpContext));
            await socket.Listen(MaxInboundFrameBytes, HttpContext.RequestAborted);
        }
        finally
        {
            await session.DisposeAsync();
            if (session.TransitionedVisibleOffline)
            {
                await BroadcastPresenceToDmPeersAsync(currentUserId, isOnline: false);
            }
        }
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
            var peerIds = await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => r.UserId != userId && dmThreadIds.Contains(r.ThreadId))
                .Select(r => r.UserId)
                .Distinct()
                .ToListAsync(CancellationToken.None);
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

        try
        {
            switch (frame.Type.Trim().ToLowerInvariant())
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

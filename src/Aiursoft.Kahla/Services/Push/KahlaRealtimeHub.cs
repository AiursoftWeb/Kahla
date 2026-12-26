using System.Threading.Channels;
using Aiursoft.AiurObserver;
using Aiursoft.AiurObserver.WebSocket;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Scanner.Abstractions;
using Microsoft.AspNetCore.Connections;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System.Net.WebSockets;

namespace Aiursoft.Kahla.Services.Push;

public sealed record UserChannelEvent(int? SourceThreadId, string Json);

public sealed class KahlaWebSocketSession : IAsyncDisposable
{
    private const int MaxOutboundQueueCapacity = 512;

    private readonly KahlaRealtimeHub _hub;
    private readonly ObservableWebSocket _socket;
    private readonly ILogger _logger;
    private readonly Channel<string> _outbound;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _drainTask;
    private int _disposed;
    private int _activeThreadId = -1;

    internal KahlaWebSocketSession(
        KahlaRealtimeHub hub,
        string userId,
        ObservableWebSocket socket,
        ILogger logger)
    {
        _hub = hub;
        UserId = userId;
        _socket = socket;
        _logger = logger;

        _outbound = Channel.CreateBounded<string>(new BoundedChannelOptions(MaxOutboundQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite
        });

        ThreadConsumer = new Consumer<string>(frame =>
        {
            EnqueueRaw(frame);
            return Task.CompletedTask;
        });

        UserConsumer = new Consumer<UserChannelEvent>(evt =>
        {
            if (evt.SourceThreadId == null || evt.SourceThreadId != ActiveThreadId)
            {
                EnqueueRaw(evt.Json);
            }

            return Task.CompletedTask;
        });

        _drainTask = Task.Run(DrainOutboundAsync);
    }

    public string UserId { get; }

    public int? ActiveThreadId
    {
        get
        {
            var id = Volatile.Read(ref _activeThreadId);
            return id < 0 ? null : id;
        }
        internal set => Volatile.Write(ref _activeThreadId, value ?? -1);
    }

    internal IConsumer<string> ThreadConsumer { get; }
    internal IConsumer<UserChannelEvent> UserConsumer { get; }
    internal ISubscription? ThreadSubscription { get; set; }
    internal ISubscription? UserSubscription { get; set; }

    public void SendFrame(WsServerFrame frame)
    {
        EnqueueRaw(KahlaRealtimeHub.SerializeFrame(frame));
    }

    internal void EnqueueRaw(string json)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_socket.Connected)
        {
            return;
        }

        if (!_outbound.Writer.TryWrite(json))
        {
            // Outbound buffer saturated by a stalled client; drop socket so client reconnects cleanly by offset.
            _logger.LogWarning("WebSocket outbound queue saturated for user {UserId}; closing slow connection.", UserId);
            _ = AbortSlowSocketAsync();
        }
    }

    private async Task AbortSlowSocketAsync()
    {
        try
        {
            await _cts.CancelAsync();
            await _socket.Close();
        }
        catch
        {
            // Ignore cleanup errors on slow/aborted sockets.
        }
    }

    private async Task DrainOutboundAsync()
    {
        try
        {
            await foreach (var frame in _outbound.Reader.ReadAllAsync(_cts.Token))
            {
                if (!_socket.Connected)
                {
                    break;
                }

                await _socket.Send(frame, _cts.Token);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ConnectionAbortedException)
        {
            // Expected when client disconnects or connection aborts.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WebSocket outbound drain terminated for user {UserId}.", UserId);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _hub.UnregisterSession(this);
        _outbound.Writer.TryComplete();
        await _cts.CancelAsync();

        try
        {
            await _drainTask;
        }
        catch
        {
            // Drain loop exceptions are handled internally.
        }

        _cts.Dispose();
    }
}

/// <summary>
/// Single user-level multiplexed WebSocket routing hub powered by Aiursoft.AiurObserver.
/// Maintains O(1) active-thread subscriptions and user-level summary notifications without blocking publishers.
/// </summary>
public class KahlaRealtimeHub(ILogger<KahlaRealtimeHub> logger) : ISingletonDependency
{
    public static readonly JsonSerializerSettings WireJsonSettings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        NullValueHandling = NullValueHandling.Ignore
    };

    private readonly object _routingLock = new();
    private readonly Dictionary<int, AsyncObservable<string>> _threadChannels = new();
    private readonly Dictionary<string, AsyncObservable<UserChannelEvent>> _userChannels = new();
    private readonly Dictionary<string, HashSet<KahlaWebSocketSession>> _sessionsByUser = new();
    private readonly Dictionary<int, HashSet<KahlaWebSocketSession>> _sessionsByThread = new();

    public bool IsUserOnline(string userId)
    {
        lock (_routingLock)
        {
            return _sessionsByUser.TryGetValue(userId, out var sessions) && sessions.Count > 0;
        }
    }

    public static string SerializeFrame(WsServerFrame frame) =>
        JsonConvert.SerializeObject(frame, WireJsonSettings);

    public KahlaWebSocketSession RegisterSession(string userId, ObservableWebSocket socket)
    {
        var session = new KahlaWebSocketSession(this, userId, socket, logger);
        lock (_routingLock)
        {
            if (!_userChannels.TryGetValue(userId, out var userChannel))
            {
                userChannel = new AsyncObservable<UserChannelEvent>();
                _userChannels[userId] = userChannel;
            }

            session.UserSubscription = userChannel.Subscribe(session.UserConsumer);
            if (!_sessionsByUser.TryGetValue(userId, out var userSessions))
            {
                userSessions = [];
                _sessionsByUser[userId] = userSessions;
            }

            userSessions.Add(session);
        }

        return session;
    }

    public void SetActiveThread(KahlaWebSocketSession session, int? newThreadId)
    {
        lock (_routingLock)
        {
            var oldThreadId = session.ActiveThreadId;
            if (oldThreadId == newThreadId)
            {
                return;
            }

            if (oldThreadId.HasValue)
            {
                DetachSessionFromThreadLocked(session, oldThreadId.Value);
            }

            if (newThreadId.HasValue)
            {
                if (!_threadChannels.TryGetValue(newThreadId.Value, out var threadChannel))
                {
                    threadChannel = new AsyncObservable<string>();
                    _threadChannels[newThreadId.Value] = threadChannel;
                }

                session.ThreadSubscription = threadChannel.Subscribe(session.ThreadConsumer);
                if (!_sessionsByThread.TryGetValue(newThreadId.Value, out var threadSessions))
                {
                    threadSessions = [];
                    _sessionsByThread[newThreadId.Value] = threadSessions;
                }

                threadSessions.Add(session);
            }

            session.ActiveThreadId = newThreadId;
        }
    }

    internal void UnregisterSession(KahlaWebSocketSession session)
    {
        lock (_routingLock)
        {
            var oldThreadId = session.ActiveThreadId;
            if (oldThreadId.HasValue)
            {
                DetachSessionFromThreadLocked(session, oldThreadId.Value);
                session.ActiveThreadId = null;
            }

            session.UserSubscription?.Unsubscribe();
            session.UserSubscription = null;
            if (_sessionsByUser.TryGetValue(session.UserId, out var userSessions))
            {
                userSessions.Remove(session);
                if (userSessions.Count == 0)
                {
                    _sessionsByUser.Remove(session.UserId);
                }
            }

            if (_userChannels.TryGetValue(session.UserId, out var userChannel) &&
                userChannel.GetListenerCount() == 0)
            {
                _userChannels.Remove(session.UserId);
            }
        }
    }

    public async Task BroadcastNewMessagesAsync(
        int threadId,
        IReadOnlyList<string> memberUserIds,
        int startOffset,
        int totalCount,
        List<ChatMessageCommit> commits,
        IReadOnlySet<string> mentionedUserIds)
    {
        if (commits.Count == 0)
        {
            return;
        }

        var last = commits[^1];
        var messagesJson = SerializeFrame(new WsServerFrame
        {
            Type = WsFrameTypes.Messages,
            ThreadId = threadId,
            StartOffset = startOffset,
            TotalCount = totalCount,
            Messages = commits
        });

        var normalUpdateEvent = new UserChannelEvent(
            threadId,
            SerializeFrame(new WsServerFrame
            {
                Type = WsFrameTypes.ThreadUpdated,
                ThreadId = threadId,
                TotalCount = totalCount,
                LastMessagePreview = last.Preview,
                LastMessageTime = last.SendTime,
                SenderId = last.SenderId,
                AtMe = false
            }));

        UserChannelEvent? atMeUpdateEvent = null;
        if (mentionedUserIds.Count > 0)
        {
            atMeUpdateEvent = new UserChannelEvent(
                threadId,
                SerializeFrame(new WsServerFrame
                {
                    Type = WsFrameTypes.ThreadUpdated,
                    ThreadId = threadId,
                    TotalCount = totalCount,
                    LastMessagePreview = last.Preview,
                    LastMessageTime = last.SendTime,
                    SenderId = last.SenderId,
                    AtMe = true
                }));
        }

        AsyncObservable<string>? threadChannel;
        List<(AsyncObservable<UserChannelEvent> Channel, bool AtMe)>? onlineUsers = null;

        lock (_routingLock)
        {
            _threadChannels.TryGetValue(threadId, out threadChannel);
            foreach (var memberId in memberUserIds)
            {
                if (_userChannels.TryGetValue(memberId, out var userChannel))
                {
                    onlineUsers ??= [];
                    onlineUsers.Add((userChannel, mentionedUserIds.Contains(memberId)));
                }
            }
        }

        if (threadChannel != null)
        {
            await threadChannel.BroadcastAsync(messagesJson);
        }

        if (onlineUsers != null)
        {
            foreach (var (channel, atMe) in onlineUsers)
            {
                await channel.BroadcastAsync(atMe && atMeUpdateEvent != null ? atMeUpdateEvent : normalUpdateEvent);
            }
        }
    }

    public async Task NotifyUserThreadUpdatedAsync(
        string userId,
        int threadId,
        int totalCount,
        string? lastMessagePreview,
        DateTime? lastMessageTime,
        string? lastMessageSenderId)
    {
        AsyncObservable<UserChannelEvent>? userChannel;
        lock (_routingLock)
        {
            _userChannels.TryGetValue(userId, out userChannel);
        }

        if (userChannel == null)
        {
            return;
        }

        var json = SerializeFrame(new WsServerFrame
        {
            Type = WsFrameTypes.ThreadUpdated,
            ThreadId = threadId,
            TotalCount = totalCount,
            LastMessagePreview = lastMessagePreview,
            LastMessageTime = lastMessageTime,
            SenderId = lastMessageSenderId,
            AtMe = false
        });
        await userChannel.BroadcastAsync(new UserChannelEvent(threadId, json));
    }

    public void DetachUserFromThread(string userId, int threadId)
    {
        lock (_routingLock)
        {
            if (!_sessionsByUser.TryGetValue(userId, out var userSessions))
            {
                return;
            }

            foreach (var session in userSessions)
            {
                if (session.ActiveThreadId == threadId)
                {
                    DetachSessionFromThreadLocked(session, threadId);
                    session.ActiveThreadId = null;
                }
            }
        }
    }

    public void RemoveThreadChannel(int threadId)
    {
        lock (_routingLock)
        {
            if (_sessionsByThread.Remove(threadId, out var threadSessions))
            {
                foreach (var session in threadSessions)
                {
                    session.ThreadSubscription?.Unsubscribe();
                    session.ThreadSubscription = null;
                    if (session.ActiveThreadId == threadId)
                    {
                        session.ActiveThreadId = null;
                    }
                }
            }

            if (_threadChannels.Remove(threadId, out var channel))
            {
                channel.RemoveAllListeners();
            }
        }
    }

    private void DetachSessionFromThreadLocked(KahlaWebSocketSession session, int threadId)
    {
        session.ThreadSubscription?.Unsubscribe();
        session.ThreadSubscription = null;

        if (_sessionsByThread.TryGetValue(threadId, out var threadSessions))
        {
            threadSessions.Remove(session);
            if (threadSessions.Count == 0)
            {
                _sessionsByThread.Remove(threadId);
            }
        }

        PruneThreadChannelLocked(threadId);
    }

    private void PruneThreadChannelLocked(int threadId)
    {
        if (_threadChannels.TryGetValue(threadId, out var channel) &&
            channel.GetListenerCount() == 0)
        {
            _threadChannels.Remove(threadId);
        }
    }
}

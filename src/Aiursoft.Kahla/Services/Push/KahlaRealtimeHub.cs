using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Aiursoft.AiurObserver;
using Aiursoft.AiurObserver.WebSocket;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Scanner.Abstractions;
using Microsoft.AspNetCore.Connections;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Aiursoft.Kahla.Services.Push;

public sealed record UserChannelEvent(int? SourceThreadId, ReadOnlyMemory<byte> Utf8Json);

public sealed class KahlaWebSocketSession : IAsyncDisposable
{
    private const int MaxOutboundQueueCapacity = 512;
    private const int MaxFramesPerMinute = 240;
    private const int MaxPushFramesPerMinute = 90;

    private readonly KahlaRealtimeHub _hub;
    private readonly ObservableWebSocket _socket;
    private readonly ILogger _logger;
    private readonly Channel<ReadOnlyMemory<byte>> _outbound;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _drainTask;
    private readonly object _rateLock = new();
    private long _rateWindowStartMs = Environment.TickCount64;
    private int _framesInWindow;
    private int _pushFramesInWindow;
    private int _disposed;
    private int _activeThreadId = -1;
    private long _lastTypingTickMs = -10_000;

    internal KahlaWebSocketSession(
        KahlaRealtimeHub hub,
        string userId,
        string displayName,
        ObservableWebSocket socket,
        ILogger logger)
    {
        _hub = hub;
        UserId = userId;
        DisplayName = displayName;
        _socket = socket;
        _logger = logger;

        _outbound = Channel.CreateBounded<ReadOnlyMemory<byte>>(new BoundedChannelOptions(MaxOutboundQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite
        });

        ThreadConsumer = new Consumer<ReadOnlyMemory<byte>>(frame =>
        {
            EnqueueRaw(frame);
            return Task.CompletedTask;
        });

        UserConsumer = new Consumer<UserChannelEvent>(evt =>
        {
            if (evt.SourceThreadId == null || evt.SourceThreadId != ActiveThreadId)
            {
                EnqueueRaw(evt.Utf8Json);
            }

            return Task.CompletedTask;
        });

        _drainTask = Task.Run(DrainOutboundAsync);
    }

    public string UserId { get; }
    public string DisplayName { get; }
    public bool TransitionedVisibleOffline { get; private set; }

    internal readonly object ThreadSwitchLock = new();

    internal bool TryConsumeTypingQuota(long minIntervalMs = 2000)
    {
        var now = Environment.TickCount64;
        var prev = Interlocked.Read(ref _lastTypingTickMs);
        if (now - prev < minIntervalMs)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _lastTypingTickMs, now, prev) == prev;
    }

    internal bool TryConsumeFrameQuota(bool isPush)
    {
        var now = Environment.TickCount64;
        lock (_rateLock)
        {
            if (now - _rateWindowStartMs >= 60_000)
            {
                _rateWindowStartMs = now;
                _framesInWindow = 0;
                _pushFramesInWindow = 0;
            }

            if (_framesInWindow >= MaxFramesPerMinute)
            {
                return false;
            }

            if (isPush && _pushFramesInWindow >= MaxPushFramesPerMinute)
            {
                return false;
            }

            _framesInWindow++;
            if (isPush)
            {
                _pushFramesInWindow++;
            }

            return true;
        }
    }

    internal Task ForceCloseAsync() => AbortSlowSocketAsync();

    public int? ActiveThreadId
    {
        get
        {
            var id = Volatile.Read(ref _activeThreadId);
            return id < 0 ? null : id;
        }
        internal set => Volatile.Write(ref _activeThreadId, value ?? -1);
    }

    internal IConsumer<ReadOnlyMemory<byte>> ThreadConsumer { get; }
    internal IConsumer<UserChannelEvent> UserConsumer { get; }
    internal ISubscription? ThreadSubscription { get; set; }
    internal ISubscription? UserSubscription { get; set; }

    public void SendFrame(WsServerFrame frame)
    {
        EnqueueRaw(KahlaRealtimeHub.SerializeFrameUtf8(frame));
    }

    internal void EnqueueRaw(ReadOnlyMemory<byte> utf8Json)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_socket.Connected)
        {
            return;
        }

        if (!_outbound.Writer.TryWrite(utf8Json))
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

                await _socket.SendUtf8(frame, _cts.Token);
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

        TransitionedVisibleOffline = _hub.UnregisterSession(this);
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
/// Uses sharded per-user and per-thread buckets with lock-free online/broadcast lookups so
/// traffic in one thread never stalls unrelated connections.
/// Lock order discipline:
/// - Per-user mutations hold only UserPresenceBucket.Lock.
/// - Per-session thread switches hold session.ThreadSwitchLock -> ThreadPresenceBucket.Lock.
/// - UserPresenceBucket.Lock and ThreadPresenceBucket.Lock are never nested.
/// </summary>
public class KahlaRealtimeHub(ILogger<KahlaRealtimeHub> logger) : ISingletonDependency
{
    private sealed class UserPresenceBucket
    {
        public readonly object Lock = new();
        public readonly HashSet<KahlaWebSocketSession> Sessions = [];
        public readonly AsyncObservable<UserChannelEvent> Channel = new();
        public bool Removed;
        public int SessionCount;
        public bool HideOnlineStatus;
    }

    private sealed class ThreadPresenceBucket
    {
        public readonly object Lock = new();
        public readonly HashSet<KahlaWebSocketSession> Sessions = [];
        public readonly AsyncObservable<ReadOnlyMemory<byte>> Channel = new();
        public bool Removed;
    }

    public static readonly JsonSerializerSettings WireJsonSettings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        NullValueHandling = NullValueHandling.Ignore
    };

    private readonly ConcurrentDictionary<string, UserPresenceBucket> _users = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<int, ThreadPresenceBucket> _threads = new();

    public const int MaxSessionsPerUser = 10;

    public bool IsUserOnline(string userId) =>
        _users.TryGetValue(userId, out var bucket) && Volatile.Read(ref bucket.SessionCount) > 0;

    public int GetActiveSessionCount(string userId) =>
        _users.TryGetValue(userId, out var bucket) ? Volatile.Read(ref bucket.SessionCount) : 0;

    public bool IsUserVisiblyOnline(string userId) =>
        _users.TryGetValue(userId, out var bucket) &&
        Volatile.Read(ref bucket.SessionCount) > 0 &&
        !Volatile.Read(ref bucket.HideOnlineStatus);

    public bool? SetUserHideOnlineStatus(string userId, bool hideOnlineStatus)
    {
        if (!_users.TryGetValue(userId, out var bucket))
        {
            return null;
        }

        lock (bucket.Lock)
        {
            if (bucket.Removed || bucket.Sessions.Count == 0)
            {
                return null;
            }

            var wasVisiblyOnline = !bucket.HideOnlineStatus;
            Volatile.Write(ref bucket.HideOnlineStatus, hideOnlineStatus);
            var isVisiblyOnline = !hideOnlineStatus;
            return wasVisiblyOnline == isVisiblyOnline ? null : isVisiblyOnline;
        }
    }

    public static string SerializeFrame(WsServerFrame frame) =>
        JsonConvert.SerializeObject(frame, WireJsonSettings);

    public static ReadOnlyMemory<byte> SerializeFrameUtf8(WsServerFrame frame) =>
        Encoding.UTF8.GetBytes(SerializeFrame(frame));

    public (KahlaWebSocketSession Session, bool TransitionedVisibleOnline)? TryRegisterSession(
        string userId,
        ObservableWebSocket socket,
        string displayName = "",
        bool hideOnlineStatus = false)
    {
        while (true)
        {
            var bucket = _users.GetOrAdd(userId, static _ => new UserPresenceBucket());
            lock (bucket.Lock)
            {
                if (bucket.Removed)
                {
                    continue;
                }

                if (bucket.Sessions.Count >= MaxSessionsPerUser)
                {
                    return null;
                }

                var session = new KahlaWebSocketSession(this, userId, displayName, socket, logger);
                var wasVisiblyOnline = bucket.Sessions.Count > 0 && !bucket.HideOnlineStatus;
                Volatile.Write(ref bucket.HideOnlineStatus, hideOnlineStatus);
                session.UserSubscription = bucket.Channel.Subscribe(session.UserConsumer);
                bucket.Sessions.Add(session);
                Volatile.Write(ref bucket.SessionCount, bucket.Sessions.Count);
                var isVisiblyOnline = !hideOnlineStatus;
                return (session, !wasVisiblyOnline && isVisiblyOnline);
            }
        }
    }

    public async Task DisconnectAllSessionsForUserAsync(string userId)
    {
        if (string.IsNullOrEmpty(userId) || !_users.TryGetValue(userId, out var bucket))
        {
            return;
        }

        KahlaWebSocketSession[] sessions;
        lock (bucket.Lock)
        {
            sessions = bucket.Sessions.ToArray();
        }

        foreach (var session in sessions)
        {
            await session.ForceCloseAsync();
        }
    }

    public async Task BroadcastThreadDissolvedAsync(int threadId, IReadOnlyList<string> memberUserIds)
    {
        var payload = SerializeFrameUtf8(new WsServerFrame
        {
            Type = WsFrameTypes.ThreadDissolved,
            ThreadId = threadId
        });

        if (_threads.TryGetValue(threadId, out var threadBucket))
        {
            await threadBucket.Channel.BroadcastAsync(payload);
        }

        var evt = new UserChannelEvent(threadId, payload);
        foreach (var memberId in memberUserIds)
        {
            if (_users.TryGetValue(memberId, out var userBucket))
            {
                await userBucket.Channel.BroadcastAsync(evt);
            }
        }
    }

    public (KahlaWebSocketSession Session, bool TransitionedVisibleOnline) RegisterSession(
        string userId,
        ObservableWebSocket socket,
        string displayName = "",
        bool hideOnlineStatus = false)
    {
        var session = new KahlaWebSocketSession(this, userId, displayName, socket, logger);
        while (true)
        {
            var bucket = _users.GetOrAdd(userId, static _ => new UserPresenceBucket());
            lock (bucket.Lock)
            {
                if (bucket.Removed)
                {
                    continue;
                }

                var wasVisiblyOnline = bucket.Sessions.Count > 0 && !bucket.HideOnlineStatus;
                Volatile.Write(ref bucket.HideOnlineStatus, hideOnlineStatus);
                session.UserSubscription = bucket.Channel.Subscribe(session.UserConsumer);
                bucket.Sessions.Add(session);
                Volatile.Write(ref bucket.SessionCount, bucket.Sessions.Count);
                var isVisiblyOnline = !hideOnlineStatus;
                return (session, !wasVisiblyOnline && isVisiblyOnline);
            }
        }
    }

    public void SetActiveThread(KahlaWebSocketSession session, int? newThreadId)
    {
        lock (session.ThreadSwitchLock)
        {
            var oldThreadId = session.ActiveThreadId;
            if (oldThreadId == newThreadId)
            {
                return;
            }

            if (oldThreadId.HasValue)
            {
                DetachSessionFromThreadLocked(session, oldThreadId.Value);
                session.ActiveThreadId = null;
            }

            if (newThreadId.HasValue)
            {
                var targetThreadId = newThreadId.Value;
                while (true)
                {
                    var bucket = _threads.GetOrAdd(targetThreadId, static _ => new ThreadPresenceBucket());
                    lock (bucket.Lock)
                    {
                        if (bucket.Removed)
                        {
                            continue;
                        }

                        session.ThreadSubscription = bucket.Channel.Subscribe(session.ThreadConsumer);
                        bucket.Sessions.Add(session);
                        break;
                    }
                }

                session.ActiveThreadId = targetThreadId;
            }
        }
    }

    internal bool UnregisterSession(KahlaWebSocketSession session)
    {
        lock (session.ThreadSwitchLock)
        {
            var oldThreadId = session.ActiveThreadId;
            if (oldThreadId.HasValue)
            {
                DetachSessionFromThreadLocked(session, oldThreadId.Value);
                session.ActiveThreadId = null;
            }
        }

        if (!_users.TryGetValue(session.UserId, out var bucket))
        {
            session.UserSubscription?.Unsubscribe();
            session.UserSubscription = null;
            return false;
        }

        lock (bucket.Lock)
        {
            var wasVisiblyOnline = bucket.Sessions.Count > 0 && !bucket.HideOnlineStatus;
            session.UserSubscription?.Unsubscribe();
            session.UserSubscription = null;

            bucket.Sessions.Remove(session);
            Volatile.Write(ref bucket.SessionCount, bucket.Sessions.Count);

            var isVisiblyOnline = bucket.Sessions.Count > 0 && !bucket.HideOnlineStatus;
            if (bucket.Sessions.Count == 0 && !bucket.Removed)
            {
                bucket.Removed = true;
                Volatile.Write(ref bucket.HideOnlineStatus, false);
                bucket.Channel.RemoveAllListeners();
                ((ICollection<KeyValuePair<string, UserPresenceBucket>>)_users)
                    .Remove(new KeyValuePair<string, UserPresenceBucket>(session.UserId, bucket));
            }

            return wasVisiblyOnline && !isVisiblyOnline;
        }
    }

    public async Task BroadcastPresenceAsync(IReadOnlyList<string> targetUserIds, string userId, bool isOnline)
    {
        if (targetUserIds.Count == 0)
        {
            return;
        }

        var evt = new UserChannelEvent(
            null,
            SerializeFrameUtf8(new WsServerFrame
            {
                Type = WsFrameTypes.Presence,
                UserId = userId,
                IsOnline = isOnline
            }));

        foreach (var targetId in targetUserIds)
        {
            if (targetId == userId)
            {
                continue;
            }

            if (_users.TryGetValue(targetId, out var bucket))
            {
                await bucket.Channel.BroadcastAsync(evt);
            }
        }
    }

    public async Task BroadcastTypingAsync(int threadId, string userId, string displayName)
    {
        if (!_threads.TryGetValue(threadId, out var bucket))
        {
            return;
        }

        var payload = SerializeFrameUtf8(new WsServerFrame
        {
            Type = WsFrameTypes.Typing,
            ThreadId = threadId,
            UserId = userId,
            DisplayName = displayName
        });
        await bucket.Channel.BroadcastAsync(payload);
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
        var messagesPayload = SerializeFrameUtf8(new WsServerFrame
        {
            Type = WsFrameTypes.Messages,
            ThreadId = threadId,
            StartOffset = startOffset,
            TotalCount = totalCount,
            Messages = commits
        });

        var normalUpdateEvent = new UserChannelEvent(
            threadId,
            SerializeFrameUtf8(new WsServerFrame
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
                SerializeFrameUtf8(new WsServerFrame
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

        if (_threads.TryGetValue(threadId, out var threadBucket))
        {
            await threadBucket.Channel.BroadcastAsync(messagesPayload);
        }

        foreach (var memberId in memberUserIds)
        {
            if (_users.TryGetValue(memberId, out var userBucket))
            {
                var atMe = mentionedUserIds.Contains(memberId);
                await userBucket.Channel.BroadcastAsync(atMe && atMeUpdateEvent != null ? atMeUpdateEvent : normalUpdateEvent);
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
        if (!_users.TryGetValue(userId, out var bucket))
        {
            return;
        }

        var payload = SerializeFrameUtf8(new WsServerFrame
        {
            Type = WsFrameTypes.ThreadUpdated,
            ThreadId = threadId,
            TotalCount = totalCount,
            LastMessagePreview = lastMessagePreview,
            LastMessageTime = lastMessageTime,
            SenderId = lastMessageSenderId,
            AtMe = false
        });
        await bucket.Channel.BroadcastAsync(new UserChannelEvent(threadId, payload));
    }

    public void DetachUserFromThread(string userId, int threadId)
    {
        if (!_users.TryGetValue(userId, out var userBucket))
        {
            return;
        }

        KahlaWebSocketSession[] sessions;
        lock (userBucket.Lock)
        {
            if (userBucket.Sessions.Count == 0)
            {
                return;
            }

            sessions = userBucket.Sessions.ToArray();
        }

        foreach (var session in sessions)
        {
            lock (session.ThreadSwitchLock)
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
        if (!_threads.TryGetValue(threadId, out var bucket))
        {
            return;
        }

        KahlaWebSocketSession[] sessions;
        lock (bucket.Lock)
        {
            if (bucket.Removed)
            {
                return;
            }

            bucket.Removed = true;
            sessions = bucket.Sessions.ToArray();
            bucket.Sessions.Clear();
            bucket.Channel.RemoveAllListeners();
            ((ICollection<KeyValuePair<int, ThreadPresenceBucket>>)_threads)
                .Remove(new KeyValuePair<int, ThreadPresenceBucket>(threadId, bucket));
        }

        foreach (var session in sessions)
        {
            lock (session.ThreadSwitchLock)
            {
                if (session.ActiveThreadId == threadId)
                {
                    session.ThreadSubscription?.Unsubscribe();
                    session.ThreadSubscription = null;
                    session.ActiveThreadId = null;
                }
            }
        }
    }

    // Caller must hold session.ThreadSwitchLock.
    private void DetachSessionFromThreadLocked(KahlaWebSocketSession session, int threadId)
    {
        session.ThreadSubscription?.Unsubscribe();
        session.ThreadSubscription = null;

        if (!_threads.TryGetValue(threadId, out var bucket))
        {
            return;
        }

        lock (bucket.Lock)
        {
            bucket.Sessions.Remove(session);
            if (bucket.Sessions.Count == 0 && !bucket.Removed && bucket.Channel.GetListenerCount() == 0)
            {
                bucket.Removed = true;
                ((ICollection<KeyValuePair<int, ThreadPresenceBucket>>)_threads)
                    .Remove(new KeyValuePair<int, ThreadPresenceBucket>(threadId, bucket));
            }
        }
    }
}

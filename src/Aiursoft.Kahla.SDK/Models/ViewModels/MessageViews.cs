using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;

namespace Aiursoft.Kahla.SDK.Models.ViewModels;

public class ChatMessageCommit
{
    public required string Id { get; init; }
    public int Offset { get; init; }
    public int ThreadId { get; init; }
    public required string SenderId { get; init; }
    public required string SenderDisplayName { get; init; }
    public required string SenderAvatarUrl { get; init; }
    public bool SenderDeleted { get; init; }
    public required string Content { get; init; }
    public required string Preview { get; init; }
    public List<string> Ats { get; init; } = [];
    public int Flags { get; init; }
    public DateTime SendTime { get; init; }
}

public class ThreadMessagesResponse : AiurResponse
{
    public int ThreadId { get; init; }
    public int TotalCount { get; init; }
    public int StartOffset { get; init; }
    public List<ChatMessageCommit> Messages { get; init; } = [];
}

public class SendMessageResponse : AiurResponse
{
    public int ThreadId { get; init; }
    public int StartOffset { get; init; }
    public int TotalCount { get; init; }
    public List<ChatMessageCommit> Messages { get; init; } = [];
}

public static class WsFrameTypes
{
    // Client -> Server
    public const string Subscribe = "subscribe";
    public const string Unsubscribe = "unsubscribe";
    public const string Push = "push";
    public const string MarkRead = "mark_read";
    public const string Typing = "typing";
    public const string Ping = "ping";

    // Server -> Client
    public const string Subscribed = "subscribed";
    public const string Unsubscribed = "unsubscribed";
    public const string Messages = "messages";
    public const string ThreadUpdated = "thread_updated";
    public const string ReadUpdated = "read_updated";
    public const string Presence = "presence";
    public const string ThreadDissolved = "thread_dissolved";
    public const string Pong = "pong";
    public const string Error = "error";
}

public class WsClientFrame
{
    public required string Type { get; set; }
    public int? ThreadId { get; set; }
    public int? Start { get; set; }
    public int? Take { get; set; }
    public int? ReadMessageIndex { get; set; }
    public List<PushMessageCommitInput>? Commits { get; set; }
}

public class WsServerFrame
{
    public required string Type { get; init; }
    public int? ThreadId { get; init; }
    public int? TotalCount { get; init; }
    public int? StartOffset { get; init; }
    public int? ReadMessageIndex { get; init; }
    public int? UnreadCount { get; init; }
    public List<ChatMessageCommit>? Messages { get; init; }
    public string? LastMessagePreview { get; init; }
    public DateTime? LastMessageTime { get; init; }
    public string? SenderId { get; init; }
    public string? UserId { get; init; }
    public bool? IsOnline { get; init; }
    public string? DisplayName { get; init; }
    public bool? AtMe { get; init; }
    public string? ErrorCode { get; init; }
    public string? Message { get; init; }
}

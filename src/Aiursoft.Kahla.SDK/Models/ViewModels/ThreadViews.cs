using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.Kahla.SDK.Models.ViewModels;

public class ThreadSummaryView
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string IconFilePath { get; init; }
    public required string IconUrl { get; init; }
    public bool HasCustomIcon { get; init; }
    public IReadOnlyList<string> MemberAvatarUrls { get; init; } = [];
    public bool IsDirectMessage { get; init; }
    public string? OwnerUserId { get; init; }
    public bool AllowMemberSoftInvitation { get; init; }
    public UserThreadRole MyRole { get; init; }
    public bool Muted { get; init; }
    public bool Pinned { get; init; }
    public bool Banned { get; init; }
    public int ReadMessageIndex { get; init; }
    public int TotalMessageCount { get; init; }
    public int UnreadCount { get; init; }
    public string? LastMessagePreview { get; init; }
    public DateTime? LastMessageTime { get; init; }
    public string? LastMessageSenderId { get; init; }
    public int MemberCount { get; init; }
    public DateTime CreateTime { get; init; }
    public UserPublicView? PeerUser { get; init; }
}

public class ThreadDetailResponse : AiurResponse
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string IconFilePath { get; init; }
    public required string IconUrl { get; init; }
    public bool HasCustomIcon { get; init; }
    public IReadOnlyList<string> MemberAvatarUrls { get; init; } = [];
    public bool IsDirectMessage { get; init; }
    public string? OwnerUserId { get; init; }
    public bool AllowDirectJoinWithoutInvitation { get; init; }
    public bool AllowSearchByName { get; init; }
    public bool AllowMemberSoftInvitation { get; init; }
    public bool AllowMembersSendMessages { get; init; }
    public bool AllowMembersEnlistAllMembers { get; init; }
    public UserThreadRole MyRole { get; init; }
    public bool Muted { get; init; }
    public bool Pinned { get; init; }
    public bool Banned { get; init; }
    public int ReadMessageIndex { get; init; }
    public int TotalMessageCount { get; init; }
    public int UnreadCount { get; init; }
    public int MemberCount { get; init; }
    public DateTime CreateTime { get; init; }
    public UserPublicView? PeerUser { get; init; }
}

public class ThreadMemberView
{
    public required UserPublicView User { get; init; }
    public UserThreadRole Role { get; init; }
    public bool IsOwner { get; init; }
    public bool Banned { get; init; }
    public DateTime JoinTime { get; init; }
}

public class ThreadPublicView
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string IconFilePath { get; init; }
    public required string IconUrl { get; init; }
    public bool AllowDirectJoinWithoutInvitation { get; init; }
    public int MemberCount { get; init; }
    public DateTime CreateTime { get; init; }
    public bool Joined { get; init; }
}

public class CreateSoftInviteResponse : AiurResponse
{
    public required string Token { get; init; }
    public int ThreadId { get; init; }
    public required string ThreadName { get; init; }
    public required string ThreadIconUrl { get; init; }
    public int MemberCount { get; init; }
    public required string InviterId { get; init; }
    public string InviterDisplayName { get; init; } = string.Empty;
    public required string InvitedUserId { get; init; }
    public bool CanSendDirectMessage { get; init; } = true;
    public DateTime ExpireTime { get; init; }
}

public class SoftInvitePreviewResponse : AiurResponse
{
    public int ThreadId { get; init; }
    public required string ThreadName { get; init; }
    public required string ThreadIconUrl { get; init; }
    public int MemberCount { get; init; }
    public required UserPublicView Inviter { get; init; }
    public DateTime ExpireTime { get; init; }
    public bool AlreadyJoined { get; init; }
}

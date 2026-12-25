using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services;

public class KahlaApiMapper(StorageService storageService) : IScopedDependency
{
    public static string BuildDirectMessageKey(string userId1, string userId2) =>
        string.CompareOrdinal(userId1, userId2) <= 0
            ? $"{userId1}:{userId2}"
            : $"{userId2}:{userId1}";

    public UserPublicView ToPublicUser(User user, HttpContext httpContext) => new()
    {
        Id = user.Id,
        UserName = user.UserName ?? string.Empty,
        DisplayName = user.DisplayName,
        Bio = user.Bio,
        AvatarRelativePath = user.AvatarRelativePath,
        AvatarUrl = $"{storageService.RelativePathToInternetUrl(user.AvatarRelativePath, httpContext)}?w=128&square=true",
        CreationTime = user.CreationTime
    };

    public ThreadSummaryView ToThreadSummary(
        ChatThread thread,
        UserThreadRelation myRelation,
        int memberCount,
        User? peerUser,
        HttpContext httpContext,
        ThreadHeadInfo? head = null)
    {
        var peerView = peerUser != null ? ToPublicUser(peerUser, httpContext) : null;
        var iconPath = thread.IsDirectMessage && peerUser != null
            ? peerUser.AvatarRelativePath
            : thread.IconFilePath;
        var name = thread.IsDirectMessage && peerUser != null
            ? peerUser.DisplayName
            : thread.Name;
        var totalMessages = head?.TotalCount ?? 0;

        return new ThreadSummaryView
        {
            Id = thread.Id,
            Name = name,
            IconFilePath = iconPath,
            IconUrl = $"{storageService.RelativePathToInternetUrl(iconPath, httpContext)}?w=128&square=true",
            IsDirectMessage = thread.IsDirectMessage,
            OwnerUserId = thread.OwnerUserId,
            MyRole = myRelation.UserThreadRole,
            Muted = myRelation.Muted,
            Pinned = myRelation.Pinned,
            Banned = myRelation.Banned,
            ReadMessageIndex = myRelation.ReadMessageIndex,
            TotalMessageCount = totalMessages,
            UnreadCount = Math.Max(0, totalMessages - myRelation.ReadMessageIndex),
            LastMessagePreview = head?.LastMessage?.Preview,
            LastMessageTime = head?.LastMessage?.SendTime,
            LastMessageSenderId = head?.LastMessage?.SenderId,
            MemberCount = memberCount,
            CreateTime = thread.CreateTime,
            PeerUser = peerView
        };
    }

    public ThreadDetailResponse ToThreadDetail(
        ChatThread thread,
        UserThreadRelation myRelation,
        int memberCount,
        User? peerUser,
        HttpContext httpContext,
        string message,
        ThreadHeadInfo? head = null)
    {
        var peerView = peerUser != null ? ToPublicUser(peerUser, httpContext) : null;
        var iconPath = thread.IsDirectMessage && peerUser != null
            ? peerUser.AvatarRelativePath
            : thread.IconFilePath;
        var name = thread.IsDirectMessage && peerUser != null
            ? peerUser.DisplayName
            : thread.Name;
        var totalMessages = head?.TotalCount ?? 0;

        return new ThreadDetailResponse
        {
            Code = Code.ResultShown,
            Message = message,
            Id = thread.Id,
            Name = name,
            IconFilePath = iconPath,
            IconUrl = $"{storageService.RelativePathToInternetUrl(iconPath, httpContext)}?w=128&square=true",
            IsDirectMessage = thread.IsDirectMessage,
            OwnerUserId = thread.OwnerUserId,
            AllowDirectJoinWithoutInvitation = thread.AllowDirectJoinWithoutInvitation,
            AllowSearchByName = thread.AllowSearchByName,
            AllowMemberSoftInvitation = thread.AllowMemberSoftInvitation,
            AllowMembersSendMessages = thread.AllowMembersSendMessages,
            AllowMembersEnlistAllMembers = thread.AllowMembersEnlistAllMembers,
            MyRole = myRelation.UserThreadRole,
            Muted = myRelation.Muted,
            Pinned = myRelation.Pinned,
            Banned = myRelation.Banned,
            ReadMessageIndex = myRelation.ReadMessageIndex,
            TotalMessageCount = totalMessages,
            UnreadCount = Math.Max(0, totalMessages - myRelation.ReadMessageIndex),
            MemberCount = memberCount,
            CreateTime = thread.CreateTime,
            PeerUser = peerView
        };
    }

    public ThreadPublicView ToPublicThread(
        ChatThread thread,
        int memberCount,
        bool joined,
        HttpContext httpContext) => new()
    {
        Id = thread.Id,
        Name = thread.Name,
        IconFilePath = thread.IconFilePath,
        IconUrl = $"{storageService.RelativePathToInternetUrl(thread.IconFilePath, httpContext)}?w=128&square=true",
        AllowDirectJoinWithoutInvitation = thread.AllowDirectJoinWithoutInvitation,
        MemberCount = memberCount,
        CreateTime = thread.CreateTime,
        Joined = joined
    };
}

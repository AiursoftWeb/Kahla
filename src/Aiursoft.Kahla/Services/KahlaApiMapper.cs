using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services;

public class KahlaApiMapper(
    StorageService storageService,
    ReadIndexWriteBehindService readIndexBuffer) : IScopedDependency
{
    public static string BuildDirectMessageKey(string userId1, string userId2) =>
        string.CompareOrdinal(userId1, userId2) <= 0
            ? $"{userId1}:{userId2}"
            : $"{userId2}:{userId1}";

    public UserPublicView ToPublicUser(User user, HttpContext httpContext, bool? isOnline = null) => new()
    {
        Id = user.Id,
        UserName = user.UserName ?? string.Empty,
        DisplayName = user.DisplayName,
        Bio = user.Bio,
        AvatarRelativePath = user.AvatarRelativePath,
        AvatarUrl = $"{storageService.RelativePathToInternetUrl(user.AvatarRelativePath, httpContext)}?w=128&square=true",
        CreationTime = user.CreationTime,
        IsOnline = isOnline
    };

    private string ToAvatarThumbUrl(string relativePath, HttpContext httpContext) =>
        $"{storageService.RelativePathToInternetUrl(relativePath, httpContext)}?w=64&square=true";

    /// <summary>
    /// Maximum member count for a group thread to be fetched via a single batched flat SQL query.
    /// Larger groups use a bounded top-9 SQL query per thread so mega-groups never materialize
    /// thousands of member rows, while keeping 100% SQLite compatibility (avoiding SQL APPLY).
    /// </summary>
    public const int BatchedCollageMemberThreshold = 200;

    public static async Task<Dictionary<int, List<(string UserId, DateTime JoinTime, string AvatarRelativePath)>>> LoadGroupCollageMembersAsync(
        TemplateDbContext dbContext,
        IReadOnlyCollection<int> groupThreadIds,
        IReadOnlyDictionary<int, string?> ownerByThreadId,
        IReadOnlyDictionary<int, int> memberCounts,
        int batchedMemberThreshold = BatchedCollageMemberThreshold,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<int, List<(string UserId, DateTime JoinTime, string AvatarRelativePath)>>(groupThreadIds.Count);
        if (groupThreadIds.Count == 0)
        {
            return result;
        }

        List<int>? batchedIds = null;
        List<int>? largeGroupIds = null;
        foreach (var tid in groupThreadIds)
        {
            if (memberCounts.GetValueOrDefault(tid, 0) > batchedMemberThreshold)
            {
                largeGroupIds ??= [];
                largeGroupIds.Add(tid);
            }
            else
            {
                batchedIds ??= [];
                batchedIds.Add(tid);
            }
        }

        if (batchedIds is { Count: > 0 })
        {
            var rows = await dbContext.UserThreadRelations
                .AsNoTracking()
                .Where(r => batchedIds.Contains(r.ThreadId))
                .Select(r => new
                {
                    r.ThreadId,
                    r.UserId,
                    r.JoinTime,
                    r.User.AvatarRelativePath
                })
                .ToListAsync(cancellationToken);

            foreach (var group in rows.GroupBy(r => r.ThreadId))
            {
                ownerByThreadId.TryGetValue(group.Key, out var ownerId);
                result[group.Key] = group
                    .OrderByDescending(m => m.UserId == ownerId)
                    .ThenBy(m => m.JoinTime)
                    .ThenBy(m => m.UserId, StringComparer.Ordinal)
                    .Take(9)
                    .Select(m => (m.UserId, m.JoinTime, m.AvatarRelativePath))
                    .ToList();
            }
        }

        if (largeGroupIds is { Count: > 0 })
        {
            foreach (var tid in largeGroupIds)
            {
                ownerByThreadId.TryGetValue(tid, out var ownerId);
                var baseQuery = dbContext.UserThreadRelations
                    .AsNoTracking()
                    .Where(r => r.ThreadId == tid);
                var orderedQuery = ownerId != null
                    ? baseQuery
                        .OrderByDescending(m => m.UserId == ownerId)
                        .ThenBy(m => m.JoinTime)
                        .ThenBy(m => m.UserId)
                    : baseQuery
                        .OrderBy(m => m.JoinTime)
                        .ThenBy(m => m.UserId);

                var topMembers = await orderedQuery
                    .Take(9)
                    .Select(m => new
                    {
                        m.UserId,
                        m.JoinTime,
                        m.User.AvatarRelativePath
                    })
                    .ToListAsync(cancellationToken);

                result[tid] = topMembers
                    .Select(m => (m.UserId, m.JoinTime, m.AvatarRelativePath))
                    .ToList();
            }
        }

        return result;
    }

    public static bool HasCustomGroupIcon(ChatThread thread) =>
        !thread.IsDirectMessage &&
        !string.Equals(thread.IconFilePath, KahlaConsts.DefaultAvatarPath, StringComparison.Ordinal);

    public IReadOnlyList<string> BuildGroupAvatarUrls(
        ChatThread thread,
        UserThreadRelation myRelation,
        IEnumerable<(string UserId, DateTime JoinTime, string AvatarRelativePath)> members,
        HttpContext httpContext)
    {
        if (thread.IsDirectMessage || HasCustomGroupIcon(thread))
        {
            return [];
        }

        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == myRelation.UserId;
        if (!thread.AllowMembersEnlistAllMembers && !isAdminOrOwner)
        {
            return [];
        }

        var ordered = members
            .OrderByDescending(m => m.UserId == thread.OwnerUserId)
            .ThenBy(m => m.JoinTime)
            .ThenBy(m => m.UserId, StringComparer.Ordinal)
            .Take(10)
            .ToList();

        if (ordered.Count == 0)
        {
            return [];
        }

        if (ordered.Count == 1)
        {
            return [ToAvatarThumbUrl(ordered[0].AvatarRelativePath, httpContext)];
        }

        if (ordered.Count == 2)
        {
            var target = ordered.FirstOrDefault(m => m.UserId != myRelation.UserId);
            var avatarPath = string.IsNullOrEmpty(target.UserId)
                ? ordered[0].AvatarRelativePath
                : target.AvatarRelativePath;
            return [ToAvatarThumbUrl(avatarPath, httpContext)];
        }

        return ordered
            .Take(9)
            .Select(m => ToAvatarThumbUrl(m.AvatarRelativePath, httpContext))
            .ToList();
    }

    public ThreadSummaryView ToThreadSummary(
        ChatThread thread,
        UserThreadRelation myRelation,
        int memberCount,
        User? peerUser,
        HttpContext httpContext,
        ThreadHeadInfo? head = null,
        IReadOnlyList<string>? memberAvatarUrls = null,
        bool? peerIsOnline = null)
    {
        var peerView = peerUser != null ? ToPublicUser(peerUser, httpContext, peerIsOnline) : null;
        var iconPath = thread.IsDirectMessage && peerUser != null
            ? peerUser.AvatarRelativePath
            : thread.IconFilePath;
        var name = thread.IsDirectMessage && peerUser != null
            ? peerUser.DisplayName
            : thread.Name;
        var totalMessages = head?.TotalCount ?? 0;
        var effectiveReadIndex = readIndexBuffer.GetEffectiveReadIndex(myRelation.UserId, thread.Id, myRelation.ReadMessageIndex);

        return new ThreadSummaryView
        {
            Id = thread.Id,
            Name = name,
            IconFilePath = iconPath,
            IconUrl = $"{storageService.RelativePathToInternetUrl(iconPath, httpContext)}?w=128&square=true",
            HasCustomIcon = HasCustomGroupIcon(thread),
            MemberAvatarUrls = memberAvatarUrls ?? [],
            IsDirectMessage = thread.IsDirectMessage,
            OwnerUserId = thread.OwnerUserId,
            AllowMemberSoftInvitation = thread.AllowMemberSoftInvitation,
            MyRole = myRelation.UserThreadRole,
            Muted = myRelation.Muted,
            Pinned = myRelation.Pinned,
            Banned = myRelation.Banned,
            ReadMessageIndex = effectiveReadIndex,
            TotalMessageCount = totalMessages,
            UnreadCount = Math.Max(0, totalMessages - effectiveReadIndex),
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
        ThreadHeadInfo? head = null,
        IReadOnlyList<string>? memberAvatarUrls = null,
        bool? peerIsOnline = null)
    {
        var peerView = peerUser != null ? ToPublicUser(peerUser, httpContext, peerIsOnline) : null;
        var iconPath = thread.IsDirectMessage && peerUser != null
            ? peerUser.AvatarRelativePath
            : thread.IconFilePath;
        var name = thread.IsDirectMessage && peerUser != null
            ? peerUser.DisplayName
            : thread.Name;
        var totalMessages = head?.TotalCount ?? 0;
        var effectiveReadIndex = readIndexBuffer.GetEffectiveReadIndex(myRelation.UserId, thread.Id, myRelation.ReadMessageIndex);

        return new ThreadDetailResponse
        {
            Code = Code.ResultShown,
            Message = message,
            Id = thread.Id,
            Name = name,
            IconFilePath = iconPath,
            IconUrl = $"{storageService.RelativePathToInternetUrl(iconPath, httpContext)}?w=128&square=true",
            HasCustomIcon = HasCustomGroupIcon(thread),
            MemberAvatarUrls = memberAvatarUrls ?? [],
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
            ReadMessageIndex = effectiveReadIndex,
            TotalMessageCount = totalMessages,
            UnreadCount = Math.Max(0, totalMessages - effectiveReadIndex),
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

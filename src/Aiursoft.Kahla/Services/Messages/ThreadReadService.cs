using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Shared SQL-provider-safe read queries for thread collage avatars and membership summaries.
/// Keeps <see cref="KahlaApiMapper"/> strictly pure (zero database I/O) while guaranteeing
/// SQLite, MySQL, and InMemory compatibility (no correlated SQL APPLY subqueries).
/// </summary>
public class ThreadReadService(
    TemplateDbContext dbContext,
    KahlaApiMapper mapper) : IScopedDependency
{
    /// <summary>
    /// Maximum member count for a group thread to be fetched via a single batched flat SQL query.
    /// Larger groups use a bounded top-9 SQL query per thread so mega-groups never materialize
    /// thousands of member rows, while keeping 100% SQLite compatibility (avoiding SQL APPLY).
    /// </summary>
    public const int BatchedCollageMemberThreshold = 200;

    public async Task<IReadOnlyList<string>> LoadSingleGroupCollageAvatarsAsync(
        ChatThread thread,
        UserThreadRelation myRelation,
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        if (thread.IsDirectMessage || KahlaApiMapper.HasCustomGroupIcon(thread))
        {
            return [];
        }

        var isAdminOrOwner = myRelation.UserThreadRole == UserThreadRole.Admin || thread.OwnerUserId == myRelation.UserId;
        if (!thread.AllowMembersEnlistAllMembers && !isAdminOrOwner)
        {
            return [];
        }

        var baseQuery = dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == thread.Id);
        var orderedQuery = thread.OwnerUserId != null
            ? baseQuery
                .OrderByDescending(m => m.UserId == thread.OwnerUserId)
                .ThenBy(m => m.JoinTime)
                .ThenBy(m => m.UserId)
            : baseQuery
                .OrderBy(m => m.JoinTime)
                .ThenBy(m => m.UserId);

        var topMembers = await orderedQuery
            .Take(9)
            .Select(m => new { m.UserId, m.JoinTime, m.User.AvatarRelativePath })
            .ToListAsync(cancellationToken);

        return mapper.BuildGroupAvatarUrls(
            thread,
            myRelation,
            topMembers.Select(m => (m.UserId, m.JoinTime, m.AvatarRelativePath)),
            httpContext);
    }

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
}

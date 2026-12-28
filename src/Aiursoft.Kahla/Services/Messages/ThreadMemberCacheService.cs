using System.Collections.Concurrent;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

public sealed record ThreadMemberEntry(string UserId, bool Muted);

/// <summary>
/// Bounded, event-invalidated thread membership cache so hot message sends do not re-query
/// all UserThreadRelations rows from SQLite/MySQL on every single commit.
/// </summary>
public class ThreadMemberCacheService : ISingletonDependency
{
    public const int MaxCachedThreads = 512;
    public const long TtlMs = 60_000;

    private readonly ConcurrentDictionary<int, (IReadOnlyList<ThreadMemberEntry> Members, long ExpiresAtMs)> _cache = new();

    public async Task<IReadOnlyList<ThreadMemberEntry>> GetMembersAsync(
        int threadId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        var now = Environment.TickCount64;
        if (_cache.TryGetValue(threadId, out var cached) && now < cached.ExpiresAtMs)
        {
            return cached.Members;
        }

        var members = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == threadId)
            .Select(r => new ThreadMemberEntry(r.UserId, r.Muted))
            .ToListAsync(cancellationToken);

        if (_cache.Count >= MaxCachedThreads && !_cache.ContainsKey(threadId))
        {
            var removed = 0;
            foreach (var key in _cache.Keys)
            {
                if (_cache.TryRemove(key, out _) && ++removed >= 64)
                {
                    break;
                }
            }
        }

        _cache[threadId] = (members, Environment.TickCount64 + TtlMs);
        return members;
    }

    public void Invalidate(int threadId)
    {
        _cache.TryRemove(threadId, out _);
    }
}

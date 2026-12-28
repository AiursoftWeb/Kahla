using System.Collections.Concurrent;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

public sealed record ThreadMemberEntry(
    string UserId,
    bool Muted,
    UserThreadRole Role = UserThreadRole.Member,
    bool Banned = false,
    int InitialReadMessageIndex = 0,
    DateTime JoinTime = default);

public sealed class ThreadAccessSnapshot
{
    public required int ThreadId { get; init; }
    public required string Name { get; init; }
    public required bool IsDirectMessage { get; init; }
    public required string? OwnerUserId { get; init; }
    public required bool AllowMembersSendMessages { get; init; }
    public required bool AllowMembersEnlistAllMembers { get; init; }
    public required string IconFilePath { get; init; }
    public required bool HasDirectMessageBlock { get; init; }
    public required IReadOnlyList<ThreadMemberEntry> Members { get; init; }
    public required IReadOnlyDictionary<string, ThreadMemberEntry> MembersByUserId { get; init; }
    public required IReadOnlyList<string> MemberUserIds { get; init; }
    public required IReadOnlyList<(string UserId, DateTime JoinTime)> CollageTopMemberKeys { get; init; }
}

/// <summary>
/// Bounded, event-invalidated thread access and membership cache so hot message sends,
/// read marks, history catch-up, and download signing execute with zero relational SQL queries.
/// </summary>
public class ThreadMemberCacheService : ISingletonDependency
{
    public const int MaxCachedThreads = 512;
    public const long TtlMs = 60_000;

    private readonly ConcurrentDictionary<int, (ThreadAccessSnapshot Snapshot, long ExpiresAtMs)> _cache = new();
    private readonly ConcurrentDictionary<string, int> _dmKeyToThreadId = new(StringComparer.Ordinal);
    private long _version;

    public ThreadAccessSnapshot? TryGetCachedSnapshot(int threadId)
    {
        var now = Environment.TickCount64;
        if (_cache.TryGetValue(threadId, out var cached) && now < cached.ExpiresAtMs)
        {
            return cached.Snapshot;
        }

        return null;
    }

    public async Task<ThreadAccessSnapshot?> GetAccessSnapshotAsync(
        int threadId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        var warm = TryGetCachedSnapshot(threadId);
        if (warm != null)
        {
            return warm;
        }

        var loadVersion = Volatile.Read(ref _version);
        var thread = await dbContext.ChatThreads
            .AsNoTracking()
            .Where(t => t.Id == threadId)
            .Select(t => new
            {
                t.Id,
                t.Name,
                t.IsDirectMessage,
                t.OwnerUserId,
                t.AllowMembersSendMessages,
                t.AllowMembersEnlistAllMembers,
                t.IconFilePath
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (thread == null)
        {
            return null;
        }

        var members = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.ThreadId == threadId)
            .Select(r => new ThreadMemberEntry(
                r.UserId,
                r.Muted,
                r.UserThreadRole,
                r.Banned,
                r.ReadMessageIndex,
                r.JoinTime))
            .ToListAsync(cancellationToken);

        var hasDirectMessageBlock = false;
        string? dmKey = null;
        if (thread.IsDirectMessage && members.Count >= 2)
        {
            var u1 = members[0].UserId;
            var u2 = members[1].UserId;
            dmKey = KahlaApiMapper.BuildDirectMessageKey(u1, u2);
            hasDirectMessageBlock = await dbContext.BlockRecords
                .AsNoTracking()
                .AnyAsync(b =>
                    (b.CreatorId == u1 && b.TargetId == u2) ||
                    (b.CreatorId == u2 && b.TargetId == u1),
                    cancellationToken);
        }

        var membersByUserId = new Dictionary<string, ThreadMemberEntry>(members.Count, StringComparer.Ordinal);
        var memberUserIds = new string[members.Count];
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            membersByUserId[m.UserId] = m;
            memberUserIds[i] = m.UserId;
        }

        var collageKeys = members
            .OrderByDescending(m => m.UserId == thread.OwnerUserId)
            .ThenBy(m => m.JoinTime)
            .ThenBy(m => m.UserId, StringComparer.Ordinal)
            .Take(9)
            .Select(m => (m.UserId, m.JoinTime))
            .ToArray();

        var snapshot = new ThreadAccessSnapshot
        {
            ThreadId = thread.Id,
            Name = thread.Name,
            IsDirectMessage = thread.IsDirectMessage,
            OwnerUserId = thread.OwnerUserId,
            AllowMembersSendMessages = thread.AllowMembersSendMessages,
            AllowMembersEnlistAllMembers = thread.AllowMembersEnlistAllMembers,
            IconFilePath = thread.IconFilePath,
            HasDirectMessageBlock = hasDirectMessageBlock,
            Members = members,
            MembersByUserId = membersByUserId,
            MemberUserIds = memberUserIds,
            CollageTopMemberKeys = collageKeys
        };

        if (Volatile.Read(ref _version) == loadVersion)
        {
            if (_cache.Count >= MaxCachedThreads && !_cache.ContainsKey(threadId))
            {
                var removed = 0;
                foreach (var key in _cache.Keys)
                {
                    if (_cache.TryRemove(key, out var evicted))
                    {
                        RemoveDmKeyMapping(evicted.Snapshot);
                        if (++removed >= 64)
                        {
                            break;
                        }
                    }
                }
            }

            _cache[threadId] = (snapshot, Environment.TickCount64 + TtlMs);
            if (dmKey != null)
            {
                _dmKeyToThreadId[dmKey] = threadId;
            }
        }

        return snapshot;
    }

    public async Task<IReadOnlyList<ThreadMemberEntry>> GetMembersAsync(
        int threadId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await GetAccessSnapshotAsync(threadId, dbContext, cancellationToken);
        return snapshot?.Members ?? [];
    }

    public void Invalidate(int threadId)
    {
        Interlocked.Increment(ref _version);
        if (_cache.TryRemove(threadId, out var removed))
        {
            RemoveDmKeyMapping(removed.Snapshot);
        }
    }

    public void InvalidateDirectMessageBetween(string userA, string userB)
    {
        Interlocked.Increment(ref _version);
        var dmKey = KahlaApiMapper.BuildDirectMessageKey(userA, userB);
        if (_dmKeyToThreadId.TryRemove(dmKey, out var threadId))
        {
            _cache.TryRemove(threadId, out _);
        }
    }

    public void InvalidateAllForUser(string userId)
    {
        Interlocked.Increment(ref _version);
        foreach (var pair in _cache)
        {
            if (pair.Value.Snapshot.MembersByUserId.ContainsKey(userId) &&
                _cache.TryRemove(pair.Key, out var removed))
            {
                RemoveDmKeyMapping(removed.Snapshot);
            }
        }
    }

    private void RemoveDmKeyMapping(ThreadAccessSnapshot snapshot)
    {
        if (snapshot.IsDirectMessage && snapshot.Members.Count >= 2)
        {
            var dmKey = KahlaApiMapper.BuildDirectMessageKey(snapshot.Members[0].UserId, snapshot.Members[1].UserId);
            _dmKeyToThreadId.TryRemove(dmKey, out _);
        }
    }
}

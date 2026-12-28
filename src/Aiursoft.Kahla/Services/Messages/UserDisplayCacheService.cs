using System.Collections.Concurrent;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Messages;

public sealed record UserDisplayEntry(string DisplayName, string AvatarRelativePath);

/// <summary>
/// Bounded, event-invalidated cache for lightweight user display metadata (DisplayName and
/// AvatarRelativePath) so hot sends, catch-up reads, and group collage avatars avoid querying
/// AspNetUsers on every request.
/// </summary>
public class UserDisplayCacheService : ISingletonDependency
{
    public const int MaxEntries = 8192;
    public const long TtlMs = 300_000;

    private readonly ConcurrentDictionary<string, (UserDisplayEntry Entry, long ExpiresAtMs)> _cache = new(StringComparer.Ordinal);
    private long _version;

    public UserDisplayEntry? TryGetCachedUser(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var now = Environment.TickCount64;
        if (_cache.TryGetValue(userId, out var cached) && now < cached.ExpiresAtMs)
        {
            return cached.Entry;
        }

        return null;
    }

    public async Task<UserDisplayEntry?> GetUserAsync(
        string userId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var warm = TryGetCachedUser(userId);
        if (warm != null)
        {
            return warm;
        }

        var loadVersion = Volatile.Read(ref _version);
        var row = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserDisplayEntry(u.DisplayName, u.AvatarRelativePath))
            .FirstOrDefaultAsync(cancellationToken);
        if (row == null)
        {
            return null;
        }

        if (Volatile.Read(ref _version) == loadVersion)
        {
            SetEntry(userId, row);
        }

        return row;
    }

    public async Task<Dictionary<string, UserDisplayEntry>> GetUsersAsync(
        IReadOnlyCollection<string> userIds,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, UserDisplayEntry>(userIds.Count, StringComparer.Ordinal);
        if (userIds.Count == 0)
        {
            return result;
        }

        List<string>? missingIds = null;
        var now = Environment.TickCount64;
        foreach (var id in userIds)
        {
            if (string.IsNullOrEmpty(id) || result.ContainsKey(id))
            {
                continue;
            }

            if (_cache.TryGetValue(id, out var cached) && now < cached.ExpiresAtMs)
            {
                result[id] = cached.Entry;
            }
            else
            {
                missingIds ??= [];
                missingIds.Add(id);
            }
        }

        if (missingIds == null || missingIds.Count == 0)
        {
            return result;
        }

        var loadVersion = Volatile.Read(ref _version);
        var fetched = await dbContext.Users
            .AsNoTracking()
            .Where(u => missingIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.AvatarRelativePath })
            .ToListAsync(cancellationToken);

        var canPopulate = Volatile.Read(ref _version) == loadVersion;
        foreach (var row in fetched)
        {
            var entry = new UserDisplayEntry(row.DisplayName, row.AvatarRelativePath);
            result[row.Id] = entry;
            if (canPopulate)
            {
                SetEntry(row.Id, entry);
            }
        }

        return result;
    }

    public void Invalidate(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        Interlocked.Increment(ref _version);
        _cache.TryRemove(userId, out _);
    }

    private void SetEntry(string userId, UserDisplayEntry entry)
    {
        if (_cache.Count >= MaxEntries && !_cache.ContainsKey(userId))
        {
            var removed = 0;
            foreach (var key in _cache.Keys)
            {
                if (_cache.TryRemove(key, out _) && ++removed >= 512)
                {
                    break;
                }
            }
        }

        _cache[userId] = (entry, Environment.TickCount64 + TtlMs);
    }
}

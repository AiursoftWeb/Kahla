using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Moderation;

public sealed record UserBanCacheEntry(bool IsBanned, DateTime? BannedUntilUtc, long ExpiresAtMs);

/// <summary>
/// Bounded short-TTL cache for user global ban status and OIDC subject hashing pepper.
/// Invalidated immediately on Ban/Unban/Delete so moderation actions take effect with zero delay.
/// </summary>
public class UserBanCacheService : ISingletonDependency
{
    public const int MaxEntries = 8192;
    public const long TtlMs = 30_000;

    private readonly ConcurrentDictionary<string, UserBanCacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _pepperLock = new(1, 1);
    private volatile string? _cachedPepper;

    public async Task<bool> IsUserBannedAsync(
        string userId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var nowMs = Environment.TickCount64;
        var utcNow = DateTime.UtcNow;
        if (_cache.TryGetValue(userId, out var cached) && nowMs < cached.ExpiresAtMs)
        {
            return cached.IsBanned && (!cached.BannedUntilUtc.HasValue || cached.BannedUntilUtc.Value > utcNow);
        }

        var state = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsBanned, u.BannedUntilUtc })
            .FirstOrDefaultAsync(cancellationToken);

        if (state == null)
        {
            SetCache(userId, false, null);
            return false;
        }

        SetCache(userId, state.IsBanned, state.BannedUntilUtc);
        return state.IsBanned && (!state.BannedUntilUtc.HasValue || state.BannedUntilUtc.Value > utcNow);
    }

    public void SetBannedState(string userId, bool isBanned, DateTime? bannedUntilUtc)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        SetCache(userId, isBanned, bannedUntilUtc);
    }

    public void Invalidate(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        _cache.TryRemove(userId, out _);
    }

    public string? TryGetCachedPepper() => _cachedPepper;

    public async Task<string> GetOrInitPepperAsync(Func<Task<string>> loaderAsync)
    {
        var existing = _cachedPepper;
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return existing;
        }

        await _pepperLock.WaitAsync();
        try
        {
            existing = _cachedPepper;
            if (!string.IsNullOrWhiteSpace(existing))
            {
                return existing;
            }

            var loaded = await loaderAsync();
            _cachedPepper = loaded;
            return loaded;
        }
        finally
        {
            _pepperLock.Release();
        }
    }

    public static string ComputeSubjectHash(string pepper, string loginProvider, string providerKey)
    {
        var input = $"{pepper}:{loginProvider.Trim()}:{providerKey.Trim()}";
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private void SetCache(string userId, bool isBanned, DateTime? bannedUntilUtc)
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

        _cache[userId] = new UserBanCacheEntry(isBanned, bannedUntilUtc, Environment.TickCount64 + TtlMs);
    }
}

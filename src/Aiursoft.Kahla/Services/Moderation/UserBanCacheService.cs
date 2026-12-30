using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Moderation;

public sealed record UserBanCacheEntry(
    bool Exists,
    bool IsBanned,
    DateTime? BannedUntilUtc,
    string? AcceptedLegalTermsVersion,
    long ExpiresAtMs);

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
        var entry = await GetOrLoadEntryAsync(userId, dbContext, cancellationToken);
        return entry != null && IsEntryCurrentlyBanned(entry, DateTime.UtcNow);
    }

    public async Task<bool> IsUserBannedOrMissingAsync(
        string userId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return true;
        }

        var entry = await GetOrLoadEntryAsync(userId, dbContext, cancellationToken);
        return entry == null || !entry.Exists || IsEntryCurrentlyBanned(entry, DateTime.UtcNow);
    }

    public async Task<bool> HasAcceptedCurrentLegalTermsAsync(
        string userId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var entry = await GetOrLoadEntryAsync(userId, dbContext, cancellationToken);
        return entry is { Exists: true } &&
               string.Equals(entry.AcceptedLegalTermsVersion, User.CurrentLegalTermsVersion, StringComparison.Ordinal);
    }

    private async Task<UserBanCacheEntry?> GetOrLoadEntryAsync(
        string userId,
        TemplateDbContext dbContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var nowMs = Environment.TickCount64;
        if (_cache.TryGetValue(userId, out var cached) && nowMs < cached.ExpiresAtMs)
        {
            return cached;
        }

        var state = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsBanned, u.BannedUntilUtc, u.AcceptedLegalTermsVersion })
            .FirstOrDefaultAsync(cancellationToken);

        return state == null
            ? SetCache(userId, exists: false, isBanned: false, bannedUntilUtc: null, acceptedLegalTermsVersion: null)
            : SetCache(
                userId,
                exists: true,
                isBanned: state.IsBanned,
                bannedUntilUtc: state.BannedUntilUtc,
                acceptedLegalTermsVersion: state.AcceptedLegalTermsVersion);
    }

    private static bool IsEntryCurrentlyBanned(UserBanCacheEntry entry, DateTime utcNow) =>
        entry.IsBanned && (!entry.BannedUntilUtc.HasValue || entry.BannedUntilUtc.Value > utcNow);

    public void SetBannedState(string userId, bool isBanned, DateTime? bannedUntilUtc)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        var existingVersion = _cache.TryGetValue(userId, out var existing) ? existing.AcceptedLegalTermsVersion : null;
        SetCache(userId, exists: true, isBanned: isBanned, bannedUntilUtc: bannedUntilUtc, acceptedLegalTermsVersion: existingVersion);
    }

    public void SetDeletedState(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        SetCache(userId, exists: false, isBanned: false, bannedUntilUtc: null, acceptedLegalTermsVersion: null);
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
            if (!string.IsNullOrWhiteSpace(loaded))
            {
                _cachedPepper = loaded;
            }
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

    private UserBanCacheEntry SetCache(
        string userId,
        bool exists,
        bool isBanned,
        DateTime? bannedUntilUtc,
        string? acceptedLegalTermsVersion)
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

        var entry = new UserBanCacheEntry(
            exists,
            isBanned,
            bannedUntilUtc,
            acceptedLegalTermsVersion,
            Environment.TickCount64 + TtlMs);
        _cache[userId] = entry;
        return entry;
    }
}

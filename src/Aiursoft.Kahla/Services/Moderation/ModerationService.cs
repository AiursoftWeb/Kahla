using System.Globalization;
using System.Security.Cryptography;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.Scanner.Abstractions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Moderation;

/// <summary>
/// Centralizes global account suspension, salted OIDC subject banlist enforcement (preventing
/// account respawn after deletion), and GDPR/PDPO-compliant account PII purge while preserving
/// anonymized shared message history and active legal-hold/abuse-report evidence.
/// </summary>
public class ModerationService(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    GlobalSettingsService globalSettingsService,
    UserBanCacheService banCache,
    UserDisplayCacheService userDisplayCache,
    ThreadMemberCacheService memberCache,
    ThreadLifecycleService threadLifecycle,
    KahlaRealtimeHub realtimeHub,
    StorageService storageService,
    ChatStorageCleanupService chatStorageCleanup,
    ILogger<ModerationService> logger) : IScopedDependency
{
    public async Task<string> GetOrInitPepperAsync()
    {
        return await banCache.GetOrInitPepperAsync(async () =>
        {
            var existing = await globalSettingsService.GetSettingValueAsync(SettingsMap.OidcBanPepper);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                return existing;
            }

            var generated = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            if (!globalSettingsService.IsOverriddenByConfig(SettingsMap.OidcBanPepper))
            {
                await globalSettingsService.UpdateSettingAsync(SettingsMap.OidcBanPepper, generated);
            }

            logger.LogInformation("Initialized moderation OIDC subject hash pepper in GlobalSettings.");
            return generated;
        });
    }

    public async Task<string> ComputeOidcSubjectHashAsync(string loginProvider, string providerKey)
    {
        var pepper = await GetOrInitPepperAsync();
        return UserBanCacheService.ComputeSubjectHash(pepper, loginProvider, providerKey);
    }

    public async Task<string?> GetPrimaryOidcSubjectHashForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var login = await dbContext.UserLogins
            .AsNoTracking()
            .Where(l => l.UserId == userId)
            .OrderBy(l => l.LoginProvider)
            .FirstOrDefaultAsync(cancellationToken);
        if (login == null)
        {
            return null;
        }

        return await ComputeOidcSubjectHashAsync(login.LoginProvider, login.ProviderKey);
    }

    public async Task<bool> IsOidcSubjectBannedAsync(
        string loginProvider,
        string providerKey,
        CancellationToken cancellationToken = default)
    {
        var subjectHash = await ComputeOidcSubjectHashAsync(loginProvider, providerKey);
        var utcNow = DateTime.UtcNow;
        return await dbContext.BannedOidcSubjects
            .AsNoTracking()
            .AnyAsync(
                b => b.SubjectHash == subjectHash &&
                     (!b.ExpiresAtUtc.HasValue || b.ExpiresAtUtc.Value > utcNow),
                cancellationToken);
    }

    public async Task BanUserAsync(
        User user,
        string reasonCategory,
        string? reasonDetail = null,
        DateTime? bannedUntilUtc = null,
        int? relatedReportId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedCategory = string.IsNullOrWhiteSpace(reasonCategory) ? "PolicyViolation" : reasonCategory.Trim();
        var normalizedDetail = string.IsNullOrWhiteSpace(reasonDetail) ? null : reasonDetail.Trim();
        var normalizedUntil = bannedUntilUtc.HasValue
            ? DateTime.SpecifyKind(bannedUntilUtc.Value, DateTimeKind.Utc)
            : (DateTime?)null;

        user.IsBanned = true;
        user.BanReason = normalizedDetail ?? normalizedCategory;
        user.BannedUntilUtc = normalizedUntil;

        await userManager.UpdateAsync(user);
        await userManager.UpdateSecurityStampAsync(user);

        await RecordOidcBansForUserAsync(user.Id, normalizedCategory, normalizedDetail, normalizedUntil, relatedReportId, cancellationToken);

        banCache.SetBannedState(user.Id, true, normalizedUntil);
        await realtimeHub.DisconnectAllSessionsForUserAsync(user.Id);
        logger.LogWarning(
            "[ModerationAudit] User {UserId} banned (category={Category}, until={Until}, reportId={ReportId}).",
            user.Id,
            normalizedCategory,
            normalizedUntil?.ToString("O", CultureInfo.InvariantCulture) ?? "permanent",
            relatedReportId);
    }

    public async Task UnbanUserAsync(
        User user,
        CancellationToken cancellationToken = default)
    {
        user.IsBanned = false;
        user.BanReason = null;
        user.BannedUntilUtc = null;
        await userManager.UpdateAsync(user);

        var logins = await dbContext.UserLogins
            .AsNoTracking()
            .Where(l => l.UserId == user.Id)
            .ToListAsync(cancellationToken);

        if (logins.Count > 0)
        {
            var hashes = new List<string>(logins.Count);
            foreach (var login in logins)
            {
                hashes.Add(await ComputeOidcSubjectHashAsync(login.LoginProvider, login.ProviderKey));
            }

            var matchingBans = await dbContext.BannedOidcSubjects
                .Where(b => hashes.Contains(b.SubjectHash))
                .ToListAsync(cancellationToken);
            if (matchingBans.Count > 0)
            {
                dbContext.BannedOidcSubjects.RemoveRange(matchingBans);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        banCache.SetBannedState(user.Id, false, null);
        logger.LogInformation("[ModerationAudit] User {UserId} unbanned.", user.Id);
    }

    public async Task PurgeUserPiiAndDeleteAsync(
        User user,
        CancellationToken cancellationToken = default)
    {
        var userId = user.Id;
        var avatarPath = user.AvatarRelativePath;
        var utcNow = DateTime.UtcNow;

        // If a banned user self-deletes, preserve their salted OIDC subject hash in BannedOidcSubjects
        // BEFORE deleting the user row (which cascades AspNetUserLogins), preventing 3-second OIDC respawn.
        if (user.IsCurrentlyBanned(utcNow))
        {
            await RecordOidcBansForUserAsync(
                userId,
                reasonCategory: "AccountBanRetainedOnDelete",
                reasonDetail: user.BanReason,
                bannedUntilUtc: user.BannedUntilUtc,
                relatedReportId: null,
                cancellationToken);
        }

        var dmThreadIds = await dbContext.UserThreadRelations
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.Thread.IsDirectMessage)
            .Select(r => r.ThreadId)
            .Distinct()
            .ToListAsync(cancellationToken);

        await realtimeHub.DisconnectAllSessionsForUserAsync(userId);

        // Delete physical avatar file and derived thumbnails if this user had a custom avatar in their own folder.
        var normalizedAvatar = ChatStorageCleanupService.NormalizeScopedLogicalPath(avatarPath);
        if (normalizedAvatar != null &&
            !string.Equals(normalizedAvatar, User.DefaultAvatarPath, StringComparison.Ordinal) &&
            normalizedAvatar.StartsWith($"avatar/{userId}/", StringComparison.Ordinal))
        {
            try
            {
                var physicalAvatar = storageService.GetFilePhysicalPath(normalizedAvatar, isVault: false);
                if (File.Exists(physicalAvatar))
                {
                    File.Delete(physicalAvatar);
                }

                chatStorageCleanup.DeleteDerivedImageCachesForFile(normalizedAvatar, isVault: false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete physical avatar file {AvatarPath} while purging user {UserId}.", normalizedAvatar, userId);
            }
        }

        // Explicitly detach Report FK references before deleting User so SetNull works identically
        // across SQLite, MySQL, and the non-relational EF Core InMemory test provider.
        var relatedReports = await dbContext.Reports
            .Where(r => r.TriggerId == userId || r.TargetId == userId)
            .ToListAsync(cancellationToken);
        if (relatedReports.Count > 0)
        {
            foreach (var r in relatedReports)
            {
                if (r.TriggerId == userId)
                {
                    r.TriggerId = null;
                }

                if (r.TargetId == userId)
                {
                    r.TargetId = null;
                }
            }

            await dbContext.SaveChangesAsync(cancellationToken);
        }

        // Delete local User row:
        // - Cascades Devices, ContactRecords, BlockRecords, UserThreadRelations, ThreadBans, AspNetUserLogins
        // - Sets Report.TriggerId / Report.TargetId to NULL (SetNull), preserving immutable snapshots & EvidenceHold
        // - Leaves ArrayDb messages intact, rendered as "Deleted User" for remaining conversation participants
        var deleteResult = await userManager.DeleteAsync(user);
        if (!deleteResult.Succeeded)
        {
            var errors = string.Join(", ", deleteResult.Errors.Select(e => e.Description));
            throw new InvalidOperationException($"Failed to delete user '{userId}': {errors}");
        }

        userDisplayCache.Invalidate(userId);
        memberCache.InvalidateAllForUser(userId);
        banCache.SetDeletedState(userId);

        // Clean up any direct-message threads where BOTH participants have now deleted their accounts,
        // unless an active LegalHold report references that thread.
        foreach (var dmThreadId in dmThreadIds)
        {
            var remainingMembers = await dbContext.UserThreadRelations
                .AsNoTracking()
                .CountAsync(r => r.ThreadId == dmThreadId, cancellationToken);
            if (remainingMembers > 0)
            {
                continue;
            }

            var hasLegalHold = await dbContext.Reports
                .AsNoTracking()
                .AnyAsync(r => r.TargetThreadId == dmThreadId && r.LegalHold, cancellationToken);
            if (hasLegalHold)
            {
                continue;
            }

            var orphanThread = await dbContext.ChatThreads.FirstOrDefaultAsync(t => t.Id == dmThreadId, cancellationToken);
            if (orphanThread != null)
            {
                dbContext.ChatThreads.Remove(orphanThread);
                await dbContext.SaveChangesAsync(cancellationToken);
                await threadLifecycle.OnThreadDissolvedAsync(dmThreadId);
            }
        }
    }

    private async Task RecordOidcBansForUserAsync(
        string userId,
        string reasonCategory,
        string? reasonDetail,
        DateTime? bannedUntilUtc,
        int? relatedReportId,
        CancellationToken cancellationToken)
    {
        var logins = await dbContext.UserLogins
            .AsNoTracking()
            .Where(l => l.UserId == userId)
            .ToListAsync(cancellationToken);

        if (logins.Count == 0)
        {
            return;
        }

        foreach (var login in logins)
        {
            var hash = await ComputeOidcSubjectHashAsync(login.LoginProvider, login.ProviderKey);
            var existing = await dbContext.BannedOidcSubjects
                .FirstOrDefaultAsync(b => b.SubjectHash == hash, cancellationToken);
            if (existing != null)
            {
                existing.ReasonCategory = reasonCategory;
                existing.ReasonDetail = reasonDetail;
                existing.ExpiresAtUtc = bannedUntilUtc;
                if (relatedReportId.HasValue)
                {
                    existing.RelatedReportId = relatedReportId;
                }
            }
            else
            {
                dbContext.BannedOidcSubjects.Add(new BannedOidcSubject
                {
                    SubjectHash = hash,
                    ReasonCategory = reasonCategory,
                    ReasonDetail = reasonDetail,
                    ExpiresAtUtc = bannedUntilUtc,
                    RelatedReportId = relatedReportId
                });
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

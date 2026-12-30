using System.Security.Cryptography;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Moderation;

/// <summary>
/// Manages legal-hold quarantine of reported chat attachments into Vault/legal-hold/{reportId}/,
/// physically isolated from Vault/chat/{threadId}/ so normal thread dissolution and 120-day retention
/// cleanup never destroy frozen evidence, while revoking ordinary member access immediately.
/// </summary>
public class EvidenceHoldService(
    TemplateDbContext dbContext,
    FeatureFoldersProvider folders,
    StorageService storageService,
    ChatStorageCleanupService chatStorageCleanup,
    ILogger<EvidenceHoldService> logger) : IScopedDependency
{
    public const string LegalHoldSubfolder = "legal-hold";

    public async Task<EvidenceHold?> QuarantineAttachmentAsync(
        int reportId,
        string originalVaultLogicalPath,
        bool legalHold,
        string? actorUserId,
        CancellationToken cancellationToken = default)
    {
        var normalized = ChatStorageCleanupService.NormalizeScopedLogicalPath(originalVaultLogicalPath);
        if (normalized == null || !normalized.StartsWith("chat/", StringComparison.Ordinal))
        {
            return null;
        }

        var report = await dbContext.Reports.FirstOrDefaultAsync(r => r.Id == reportId, cancellationToken);
        if (report == null)
        {
            return null;
        }

        var existingHold = await dbContext.EvidenceHolds
            .FirstOrDefaultAsync(
                e => e.ReportId == reportId && e.OriginalAttachmentPath == normalized,
                cancellationToken);
        if (existingHold != null)
        {
            if (legalHold && !existingHold.LegalHold)
            {
                existingHold.LegalHold = true;
                report.LegalHold = true;
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return existingHold;
        }

        var sourcePhysical = storageService.GetFilePhysicalPath(normalized, isVault: true);
        if (!File.Exists(sourcePhysical))
        {
            logger.LogWarning(
                "[ModerationAudit] Cannot quarantine missing attachment '{Path}' for Report #{ReportId}.",
                normalized,
                reportId);
            return null;
        }

        var rawName = Path.GetFileName(normalized);
        if (rawName.Length > 100)
        {
            var ext = Path.GetExtension(rawName);
            var stem = Path.GetFileNameWithoutExtension(rawName);
            rawName = stem[..Math.Max(1, 100 - ext.Length)] + ext;
        }

        var quarantinedRelative = $"{LegalHoldSubfolder}/{reportId}/{Guid.NewGuid():N}_{rawName}";
        var quarantinedPhysical = storageService.GetFilePhysicalPath(quarantinedRelative, isVault: true);
        var quarantinedDir = Path.GetDirectoryName(quarantinedPhysical)!;
        Directory.CreateDirectory(quarantinedDir);

        string sha256Hex;
        long fileSize;
        try
        {
            await using (var src = new FileStream(sourcePhysical, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var dst = new FileStream(quarantinedPhysical, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                fileSize = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    await dst.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    fileSize += read;
                }

                sha256Hex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }
        }
        catch
        {
            if (File.Exists(quarantinedPhysical))
            {
                try { File.Delete(quarantinedPhysical); } catch { /* ignore cleanup error */ }
            }

            throw;
        }

        // Remove original from Vault/chat and purge derived image caches so ordinary members can no longer access it.
        try
        {
            File.Delete(sourcePhysical);
            chatStorageCleanup.DeleteDerivedImageCachesForFile(normalized, isVault: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[ModerationAudit] Quarantined copy created but failed to remove original '{Path}'.", normalized);
        }

        var now = DateTime.UtcNow;
        var hold = new EvidenceHold
        {
            ReportId = reportId,
            OriginalAttachmentPath = normalized,
            QuarantinedPath = quarantinedRelative,
            Sha256Hash = sha256Hex,
            FileSizeBytes = fileSize,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddDays(180),
            LegalHold = legalHold,
            CreatedByUserId = actorUserId
        };
        dbContext.EvidenceHolds.Add(hold);
        if (legalHold)
        {
            report.LegalHold = true;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogWarning(
            "[ModerationAudit] Moderator {ActorUserId} quarantined '{OriginalPath}' -> '{QuarantinedPath}' (SHA256={Sha256}, LegalHold={LegalHold}) for Report #{ReportId}.",
            actorUserId ?? "system",
            normalized,
            quarantinedRelative,
            sha256Hex,
            legalHold,
            reportId);

        return hold;
    }

    public async Task<(string PhysicalPath, string DownloadFileName)?> OpenForModeratorAsync(
        int evidenceId,
        string moderatorUserId,
        CancellationToken cancellationToken = default)
    {
        var hold = await dbContext.EvidenceHolds
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == evidenceId, cancellationToken);
        if (hold == null)
        {
            return null;
        }

        var normalized = ChatStorageCleanupService.NormalizeScopedLogicalPath(hold.QuarantinedPath);
        if (normalized == null || !normalized.StartsWith($"{LegalHoldSubfolder}/", StringComparison.Ordinal))
        {
            return null;
        }

        var legalHoldRoot = Path.GetFullPath(Path.Combine(folders.GetVaultFolder(), LegalHoldSubfolder));
        var physicalPath = Path.GetFullPath(storageService.GetFilePhysicalPath(normalized, isVault: true));
        if (!physicalPath.StartsWith(legalHoldRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !File.Exists(physicalPath))
        {
            return null;
        }

        logger.LogWarning(
            "[ModerationAudit] Moderator {ModeratorUserId} downloaded EvidenceHold #{EvidenceId} for Report #{ReportId} (SHA256={Sha256}).",
            moderatorUserId,
            hold.Id,
            hold.ReportId,
            hold.Sha256Hash);

        var fileName = Path.GetFileName(hold.OriginalAttachmentPath);
        return (physicalPath, string.IsNullOrWhiteSpace(fileName) ? Path.GetFileName(physicalPath) : fileName);
    }
}

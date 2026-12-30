using System.Globalization;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.BackgroundJobs;

/// <summary>
/// Streams private chat Vault folders, expired chat attachments past retention, orphaned ArrayDb
/// message partitions, unreferenced thread icons, and stale derived image caches in bounded batches
/// so memory and DB load stay constant regardless of total threads or files.
/// </summary>
public class OrphanChatStorageCleanupJob(
    TemplateDbContext dbContext,
    FeatureFoldersProvider folders,
    MessageStorageService messageStorage,
    ChatStorageCleanupService chatStorageCleanup,
    GlobalSettingsService globalSettingsService,
    IHostApplicationLifetime appLifetime,
    ILogger<OrphanChatStorageCleanupJob> logger) : IBackgroundJob
{
    private const int BatchSize = 256;
    private static readonly TimeSpan GracePeriod = TimeSpan.FromHours(7);

    public string Name => "Orphan Chat Storage Cleanup";

    public string Description =>
        "Streams private chat Vault folders (excluding Vault/legal-hold), ArrayDb message partitions, and thread icons in bounded batches " +
        "to remove files belonging to dissolved threads or replaced thread icons older than 7 hours.";

    public async Task ExecuteAsync()
    {
        var cancellationToken = appLifetime.ApplicationStopping;
        logger.LogInformation("OrphanChatStorageCleanupJob started.");

        var cutoff = DateTime.UtcNow - GracePeriod;

        var deletedVaultDirs = await CleanupOrphanVaultChatFoldersAsync(cutoff, cancellationToken);
        var retentionDays = Math.Max(0, await globalSettingsService.GetIntSettingAsync(SettingsMap.ChatAttachmentRetentionDays));
        var expiredAttachments = retentionDays > 0
            ? await CleanupExpiredChatAttachmentsAsync(retentionDays, cancellationToken)
            : 0;
        var deletedPartitions = await CleanupOrphanArrayDbPartitionsAsync(cutoff, cancellationToken);
        var deletedIcons = await CleanupOrphanThreadIconsAsync(cutoff, cancellationToken);
        var deletedDerived =
            chatStorageCleanup.CleanupOrphanDerivedCaches("Vault", "chat", cutoff) +
            chatStorageCleanup.CleanupOrphanDerivedCaches("Workspace", "thread-icons", cutoff);

        logger.LogInformation(
            "OrphanChatStorageCleanupJob finished. Removed {VaultDirs} Vault thread dir(s), {Expired} expired attachment entry/entries (retention {RetentionDays}d), {Partitions} ArrayDb partition(s), {Icons} orphan thread icon(s), and {Derived} derived cache file(s).",
            deletedVaultDirs,
            expiredAttachments,
            retentionDays,
            deletedPartitions,
            deletedIcons,
            deletedDerived);
    }

    private async Task<int> CleanupOrphanVaultChatFoldersAsync(DateTime cutoff, CancellationToken cancellationToken)
    {
        // Strictly scoped to Vault/chat — NEVER touches Vault/legal-hold/.
        var chatVaultRoot = Path.Combine(folders.GetVaultFolder(), "chat");
        if (!Directory.Exists(chatVaultRoot))
        {
            return 0;
        }

        var batch = new List<(int ThreadId, string ThreadDir)>(BatchSize);
        var deleted = 0;

        foreach (var threadDir in Directory.EnumerateDirectories(chatVaultRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dirName = Path.GetFileName(threadDir);
            if (!int.TryParse(dirName, out var threadId))
            {
                continue;
            }

            batch.Add((threadId, threadDir));
            if (batch.Count >= BatchSize)
            {
                deleted += await DeleteOrphanVaultBatchAsync(batch, cutoff);
                batch.Clear();
                await Task.Yield();
            }
        }

        if (batch.Count > 0)
        {
            deleted += await DeleteOrphanVaultBatchAsync(batch, cutoff);
            batch.Clear();
        }

        return deleted;
    }

    private async Task<int> DeleteOrphanVaultBatchAsync(List<(int ThreadId, string ThreadDir)> batch, DateTime cutoff)
    {
        var ids = batch.Select(x => x.ThreadId).Distinct().ToList();
        var existingIds = (await dbContext.ChatThreads
            .AsNoTracking()
            .Where(t => ids.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync()).ToHashSet();

        var deleted = 0;
        foreach (var (threadId, threadDir) in batch)
        {
            if (existingIds.Contains(threadId) || HasAnyRecentEntry(threadDir, cutoff))
            {
                continue;
            }

            try
            {
                chatStorageCleanup.DeleteThreadStorageDirectories(threadId);
                deleted++;
                logger.LogInformation("OrphanChatStorageCleanupJob: deleted orphan Vault folder chat/{ThreadId}.", threadId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "OrphanChatStorageCleanupJob: failed to delete orphan Vault folder chat/{ThreadId}.", threadId);
            }
        }

        return deleted;
    }

    private async Task<int> CleanupOrphanArrayDbPartitionsAsync(DateTime cutoff, CancellationToken cancellationToken)
    {
        var deleted = 0;
        foreach (var chunk in messageStorage.GetExistingPartitionIds().Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existingIds = (await dbContext.ChatThreads
                .AsNoTracking()
                .Where(t => chunk.Contains(t.Id))
                .Select(t => t.Id)
                .ToListAsync()).ToHashSet();

            foreach (var threadId in chunk)
            {
                if (existingIds.Contains(threadId))
                {
                    continue;
                }

                var structureFile = Path.Combine(
                    messageStorage.StorageDirectory,
                    $"{MessageStorageService.DatabaseName}_{threadId}_structure.dat");
                if (File.Exists(structureFile) && File.GetLastWriteTimeUtc(structureFile) >= cutoff)
                {
                    continue;
                }

                try
                {
                    await messageStorage.DeleteThreadPartitionAsync(threadId);
                    deleted++;
                    logger.LogInformation("OrphanChatStorageCleanupJob: deleted orphan ArrayDb partition for thread {ThreadId}.", threadId);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "OrphanChatStorageCleanupJob: failed to delete orphan ArrayDb partition {ThreadId}.", threadId);
                }
            }

            await Task.Yield();
        }

        return deleted;
    }

    private async Task<int> CleanupOrphanThreadIconsAsync(DateTime cutoff, CancellationToken cancellationToken)
    {
        var workspace = folders.GetWorkspaceFolder();
        var iconsRoot = Path.Combine(workspace, "thread-icons");
        if (!Directory.Exists(iconsRoot))
        {
            return 0;
        }

        var batch = new List<(string PhysicalPath, string RelativePath, int? ScopedThreadId)>(BatchSize);
        var deleted = 0;

        foreach (var file in Directory.EnumerateFiles(iconsRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = Path.GetRelativePath(workspace, file).Replace('\\', '/');
            if (string.Equals(relativePath, KahlaConsts.DefaultAvatarPath, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                if (File.GetLastWriteTimeUtc(file) >= cutoff)
                {
                    continue;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "OrphanChatStorageCleanupJob: skipped stat for thread icon '{RelativePath}'.", relativePath);
                continue;
            }

            var segments = relativePath.Split('/');
            int? scopedThreadId = segments.Length == 3 &&
                                  string.Equals(segments[0], "thread-icons", StringComparison.Ordinal) &&
                                  int.TryParse(segments[1], out var parsedId)
                ? parsedId
                : null;
            batch.Add((file, relativePath, scopedThreadId));

            if (batch.Count >= BatchSize)
            {
                deleted += await DeleteOrphanIconBatchAsync(batch);
                batch.Clear();
                await Task.Yield();
            }
        }

        if (batch.Count > 0)
        {
            deleted += await DeleteOrphanIconBatchAsync(batch);
            batch.Clear();
        }

        chatStorageCleanup.PruneEmptyDirectories(iconsRoot, cutoff);
        return deleted;
    }

    private async Task<int> DeleteOrphanIconBatchAsync(List<(string PhysicalPath, string RelativePath, int? ScopedThreadId)> batch)
    {
        var threadIds = batch
            .Where(x => x.ScopedThreadId.HasValue)
            .Select(x => x.ScopedThreadId!.Value)
            .Distinct()
            .ToList();
        var flatPaths = batch
            .Where(x => !x.ScopedThreadId.HasValue)
            .Select(x => x.RelativePath)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var referencedIcons = new HashSet<string>(StringComparer.Ordinal);
        if (threadIds.Count > 0)
        {
            var scopedRefs = await dbContext.ChatThreads
                .AsNoTracking()
                .Where(t => threadIds.Contains(t.Id))
                .Select(t => t.IconFilePath)
                .ToListAsync();
            foreach (var r in scopedRefs)
            {
                referencedIcons.Add(r);
            }
        }

        if (flatPaths.Count > 0)
        {
            var flatRefs = await dbContext.ChatThreads
                .AsNoTracking()
                .Where(t => flatPaths.Contains(t.IconFilePath))
                .Select(t => t.IconFilePath)
                .ToListAsync();
            foreach (var r in flatRefs)
            {
                referencedIcons.Add(r);
            }
        }

        var deleted = 0;
        foreach (var (physicalPath, relativePath, _) in batch)
        {
            if (referencedIcons.Contains(relativePath))
            {
                continue;
            }

            try
            {
                File.Delete(physicalPath);
                chatStorageCleanup.DeleteDerivedImageCachesForFile(relativePath, isVault: false);
                deleted++;
                logger.LogInformation("OrphanChatStorageCleanupJob: deleted orphan thread icon '{RelativePath}'.", relativePath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "OrphanChatStorageCleanupJob: failed to delete orphan thread icon '{RelativePath}'.", relativePath);
            }
        }

        return deleted;
    }

    private async Task<int> CleanupExpiredChatAttachmentsAsync(int retentionDays, CancellationToken cancellationToken)
    {
        // Strictly scoped to Vault/chat — NEVER touches Vault/legal-hold/.
        var vaultRoot = folders.GetVaultFolder();
        var chatVaultRoot = Path.Combine(vaultRoot, "chat");
        if (!Directory.Exists(chatVaultRoot))
        {
            return 0;
        }

        var retentionCutoff = DateTime.UtcNow.AddDays(-retentionDays);
        var legalHoldThreadIds = (await dbContext.Reports
            .AsNoTracking()
            .Where(r => r.LegalHold && r.TargetThreadId != null)
            .Select(r => r.TargetThreadId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken))
            .ToHashSet();
        var deleted = 0;

        foreach (var threadDir in Directory.EnumerateDirectories(chatVaultRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            var threadName = Path.GetFileName(threadDir);
            if (!int.TryParse(threadName, out var threadId))
            {
                continue;
            }

            if (legalHoldThreadIds.Contains(threadId))
            {
                logger.LogInformation(
                    "OrphanChatStorageCleanupJob: skipping expired attachment cleanup for thread {ThreadId} due to active Legal Hold.",
                    threadId);
                continue;
            }

            // Fast date-directory pruning for chat/{threadId}/{yyyy}/{MM}/{dd}
            foreach (var entry in Directory.EnumerateDirectories(threadDir))
            {
                var yearName = Path.GetFileName(entry);
                if (yearName.Length == 4 && int.TryParse(yearName, out var year))
                {
                    if (year > retentionCutoff.Year)
                    {
                        continue;
                    }

                    foreach (var monthDir in Directory.EnumerateDirectories(entry))
                    {
                        var monthName = Path.GetFileName(monthDir);
                        if (int.TryParse(monthName, out var month) &&
                            year == retentionCutoff.Year &&
                            month > retentionCutoff.Month)
                        {
                            continue;
                        }

                        foreach (var dayDir in Directory.EnumerateDirectories(monthDir))
                        {
                            var dayName = Path.GetFileName(dayDir);
                            if (DateTime.TryParseExact(
                                    $"{yearName}-{monthName}-{dayName}",
                                    "yyyy-MM-dd",
                                    CultureInfo.InvariantCulture,
                                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                                    out var dayStartUtc))
                            {
                                if (dayStartUtc > retentionCutoff)
                                {
                                    continue;
                                }

                                if (dayStartUtc.AddDays(1) < retentionCutoff &&
                                    !HasAnyRecentEntry(dayDir, retentionCutoff))
                                {
                                    try
                                    {
                                        Directory.Delete(dayDir, recursive: true);
                                        chatStorageCleanup.DeleteDerivedVaultSubdirectory($"chat/{threadId}/{yearName}/{monthName}/{dayName}");
                                        deleted++;
                                    }
                                    catch (Exception ex)
                                    {
                                        logger.LogWarning(ex, "Failed to delete expired Vault day directory chat/{ThreadId}/{Y}/{M}/{D}.", threadId, yearName, monthName, dayName);
                                    }

                                    continue;
                                }
                            }

                            deleted += DeleteExpiredFilesIndividually(dayDir, vaultRoot, retentionCutoff);
                        }
                    }
                }
                else
                {
                    deleted += DeleteExpiredFilesIndividually(entry, vaultRoot, retentionCutoff);
                }
            }

            // Handle any flat files placed directly under chat/{threadId}
            foreach (var flatFile in Directory.EnumerateFiles(threadDir))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(flatFile) >= retentionCutoff)
                    {
                        continue;
                    }

                    var rel = Path.GetRelativePath(vaultRoot, flatFile).Replace('\\', '/');
                    File.Delete(flatFile);
                    chatStorageCleanup.DeleteDerivedImageCachesForFile(rel, isVault: true);
                    deleted++;
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Skipped expired flat file {File}.", flatFile);
                }
            }

            chatStorageCleanup.PruneEmptyDirectories(threadDir, retentionCutoff);
        }

        return deleted;
    }

    private int DeleteExpiredFilesIndividually(string directory, string vaultRoot, DateTime retentionCutoff)
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) >= retentionCutoff)
                {
                    continue;
                }

                var rel = Path.GetRelativePath(vaultRoot, file).Replace('\\', '/');
                File.Delete(file);
                chatStorageCleanup.DeleteDerivedImageCachesForFile(rel, isVault: true);
                deleted++;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Skipped expired chat file {File}.", file);
            }
        }

        return deleted;
    }

    private static bool HasAnyRecentEntry(string directory, DateTime cutoff)
    {
        if (Directory.GetLastWriteTimeUtc(directory) >= cutoff)
        {
            // Also check files inside so newly written files prevent premature deletion
            if (!Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any())
            {
                return true;
            }
        }

        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Any(file => File.GetLastWriteTimeUtc(file) >= cutoff);
    }
}

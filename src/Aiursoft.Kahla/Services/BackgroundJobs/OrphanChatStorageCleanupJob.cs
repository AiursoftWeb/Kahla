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
/// Reclaims orphaned chat media directories in Vault, expired chat attachments past retention,
/// orphaned ArrayDb message partitions, unreferenced thread icons, and stale derived image caches.
/// </summary>
public class OrphanChatStorageCleanupJob(
    TemplateDbContext dbContext,
    FeatureFoldersProvider folders,
    MessageStorageService messageStorage,
    ChatStorageCleanupService chatStorageCleanup,
    GlobalSettingsService globalSettingsService,
    ILogger<OrphanChatStorageCleanupJob> logger) : IBackgroundJob
{
    private static readonly TimeSpan GracePeriod = TimeSpan.FromHours(7);

    public string Name => "Orphan Chat Storage Cleanup";

    public string Description =>
        "Scans private chat Vault folders, ArrayDb message partitions, and thread icons to remove " +
        "files belonging to dissolved threads or replaced thread icons older than 7 hours.";

    public async Task ExecuteAsync()
    {
        logger.LogInformation("OrphanChatStorageCleanupJob started.");

        var activeThreads = await dbContext.ChatThreads
            .AsNoTracking()
            .Select(t => new { t.Id, t.IconFilePath })
            .ToListAsync();

        var activeThreadIds = activeThreads.Select(t => t.Id).ToHashSet();
        var referencedIcons = activeThreads
            .Select(t => t.IconFilePath)
            .ToHashSet(StringComparer.Ordinal);
        referencedIcons.Add(KahlaConsts.DefaultAvatarPath);

        var cutoff = DateTime.UtcNow - GracePeriod;

        var deletedVaultDirs = CleanupOrphanVaultChatFolders(activeThreadIds, cutoff);
        var retentionDays = Math.Max(0, await globalSettingsService.GetIntSettingAsync(SettingsMap.ChatAttachmentRetentionDays));
        var expiredAttachments = retentionDays > 0
            ? CleanupExpiredChatAttachments(retentionDays)
            : 0;
        var deletedPartitions = await CleanupOrphanArrayDbPartitionsAsync(activeThreadIds, cutoff);
        var deletedIcons = CleanupOrphanThreadIcons(referencedIcons, cutoff);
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

    private int CleanupOrphanVaultChatFolders(HashSet<int> activeThreadIds, DateTime cutoff)
    {
        var chatVaultRoot = Path.Combine(folders.GetVaultFolder(), "chat");
        if (!Directory.Exists(chatVaultRoot))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var threadDir in Directory.EnumerateDirectories(chatVaultRoot))
        {
            var dirName = Path.GetFileName(threadDir);
            if (!int.TryParse(dirName, out var threadId) || activeThreadIds.Contains(threadId))
            {
                continue;
            }

            if (HasAnyRecentEntry(threadDir, cutoff))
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

    private async Task<int> CleanupOrphanArrayDbPartitionsAsync(HashSet<int> activeThreadIds, DateTime cutoff)
    {
        var deleted = 0;
        foreach (var threadId in messageStorage.GetExistingPartitionIds())
        {
            if (activeThreadIds.Contains(threadId))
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

        return deleted;
    }

    private int CleanupOrphanThreadIcons(HashSet<string> referencedIcons, DateTime cutoff)
    {
        var workspace = folders.GetWorkspaceFolder();
        var iconsRoot = Path.Combine(workspace, "thread-icons");
        if (!Directory.Exists(iconsRoot))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(iconsRoot, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(workspace, file).Replace('\\', '/');
            if (referencedIcons.Contains(relativePath))
            {
                continue;
            }

            try
            {
                if (File.GetLastWriteTimeUtc(file) >= cutoff)
                {
                    continue;
                }

                File.Delete(file);
                chatStorageCleanup.DeleteDerivedImageCachesForFile(relativePath, isVault: false);
                deleted++;
                logger.LogInformation("OrphanChatStorageCleanupJob: deleted orphan thread icon '{RelativePath}'.", relativePath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "OrphanChatStorageCleanupJob: failed to delete orphan thread icon '{RelativePath}'.", relativePath);
            }
        }

        // Prune empty thread-icon subdirectories
        foreach (var dir in Directory.EnumerateDirectories(iconsRoot))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any() &&
                    Directory.GetLastWriteTimeUtc(dir) < cutoff)
                {
                    Directory.Delete(dir);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "OrphanChatStorageCleanupJob: skipped pruning directory {Dir}.", dir);
            }
        }

        return deleted;
    }

    private int CleanupExpiredChatAttachments(int retentionDays)
    {
        var vaultRoot = folders.GetVaultFolder();
        var chatVaultRoot = Path.Combine(vaultRoot, "chat");
        if (!Directory.Exists(chatVaultRoot))
        {
            return 0;
        }

        var retentionCutoff = DateTime.UtcNow.AddDays(-retentionDays);
        var deleted = 0;

        foreach (var threadDir in Directory.EnumerateDirectories(chatVaultRoot))
        {
            var threadName = Path.GetFileName(threadDir);
            if (!int.TryParse(threadName, out var threadId))
            {
                continue;
            }

            // Fast date-directory pruning for chat/{threadId}/{yyyy}/{MM}/{dd}
            foreach (var entry in Directory.EnumerateDirectories(threadDir))
            {
                var yearName = Path.GetFileName(entry);
                if (yearName.Length == 4 && int.TryParse(yearName, out _))
                {
                    foreach (var monthDir in Directory.EnumerateDirectories(entry))
                    {
                        var monthName = Path.GetFileName(monthDir);
                        foreach (var dayDir in Directory.EnumerateDirectories(monthDir))
                        {
                            var dayName = Path.GetFileName(dayDir);
                            if (DateTime.TryParseExact(
                                    $"{yearName}-{monthName}-{dayName}",
                                    "yyyy-MM-dd",
                                    CultureInfo.InvariantCulture,
                                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                                    out var dayStartUtc) &&
                                dayStartUtc.AddDays(1) < retentionCutoff &&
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
                            }
                            else
                            {
                                deleted += DeleteExpiredFilesIndividually(dayDir, vaultRoot, retentionCutoff);
                            }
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

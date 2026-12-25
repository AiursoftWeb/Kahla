using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.BackgroundJobs;

/// <summary>
/// Reclaims orphaned chat media directories in Vault, orphaned ArrayDb message partitions,
/// and unreferenced thread icons in Workspace after a 7-hour upload grace period.
/// </summary>
public class OrphanChatStorageCleanupJob(
    TemplateDbContext dbContext,
    FeatureFoldersProvider folders,
    MessageStorageService messageStorage,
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
        var deletedPartitions = await CleanupOrphanArrayDbPartitionsAsync(activeThreadIds, cutoff);
        var deletedIcons = CleanupOrphanThreadIcons(referencedIcons, cutoff);

        logger.LogInformation(
            "OrphanChatStorageCleanupJob finished. Removed {VaultDirs} Vault thread dir(s), {Partitions} ArrayDb partition(s), and {Icons} orphan thread icon(s).",
            deletedVaultDirs,
            deletedPartitions,
            deletedIcons);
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
                Directory.Delete(threadDir, recursive: true);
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

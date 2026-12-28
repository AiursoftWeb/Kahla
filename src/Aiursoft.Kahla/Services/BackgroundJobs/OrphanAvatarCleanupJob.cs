using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services.FileStorage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.BackgroundJobs;

/// <summary>
/// Streams the avatar storage directory in bounded batches and deletes image files older than
/// 7 hours that are no longer referenced by any user account, avoiding full-table or full-directory loads.
/// </summary>
public class OrphanAvatarCleanupJob(
    UserManager<User> userManager,
    FeatureFoldersProvider folders,
    ChatStorageCleanupService chatStorageCleanup,
    ILogger<OrphanAvatarCleanupJob> logger) : IBackgroundJob
{
    private const int BatchSize = 256;

    // The job runs every 6 hours. Keeping new files for one full interval plus
    // a buffer prevents an upload from being deleted before the user record is saved.
    private static readonly TimeSpan GracePeriod = TimeSpan.FromHours(7);

    public string Name => "Orphan Avatar Cleanup";

    public string Description =>
        "Scans the avatar storage directory in bounded batches and deletes image files " +
        "that are no longer referenced by any user account, freeing disk space. " +
        "Files newer than 7 hours are always kept to prevent upload races.";

    public async Task ExecuteAsync()
    {
        logger.LogInformation("OrphanAvatarCleanupJob started.");

        var workspace = folders.GetWorkspaceFolder();
        var avatarDir = Path.Combine(workspace, "avatar");
        if (!Directory.Exists(avatarDir))
        {
            logger.LogInformation("OrphanAvatarCleanupJob: avatar directory does not exist — nothing to clean.");
            return;
        }

        var cutoff = DateTime.UtcNow - GracePeriod;
        var batch = new List<(string PhysicalPath, string RelativePath, string? ScopedUserId)>(BatchSize);
        var scannedCount = 0;
        var deletedCount = 0;

        foreach (var physicalPath in Directory.EnumerateFiles(avatarDir, "*", SearchOption.AllDirectories))
        {
            scannedCount++;
            var relativePath = Path.GetRelativePath(workspace, physicalPath).Replace('\\', '/');
            if (string.Equals(relativePath, User.DefaultAvatarPath, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                if (File.GetLastWriteTimeUtc(physicalPath) >= cutoff)
                {
                    continue;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "OrphanAvatarCleanupJob: skipped stat for '{RelativePath}'.", relativePath);
                continue;
            }

            var segments = relativePath.Split('/');
            string? scopedUserId = segments.Length == 3 &&
                                   string.Equals(segments[0], "avatar", StringComparison.Ordinal)
                ? segments[1]
                : null;
            batch.Add((physicalPath, relativePath, scopedUserId));

            if (batch.Count >= BatchSize)
            {
                deletedCount += await ProcessBatchAsync(batch);
                batch.Clear();
                await Task.Yield();
            }
        }

        if (batch.Count > 0)
        {
            deletedCount += await ProcessBatchAsync(batch);
            batch.Clear();
        }

        chatStorageCleanup.PruneEmptyDirectories(avatarDir, cutoff);
        var deletedDerived = chatStorageCleanup.CleanupOrphanDerivedCaches("Workspace", "avatar", cutoff);

        logger.LogInformation(
            "OrphanAvatarCleanupJob finished. {Deleted}/{Total} orphan file(s) and {Derived} derived cache file(s) removed.",
            deletedCount, scannedCount, deletedDerived);
    }

    private async Task<int> ProcessBatchAsync(List<(string PhysicalPath, string RelativePath, string? ScopedUserId)> batch)
    {
        var userIds = batch
            .Where(x => x.ScopedUserId != null)
            .Select(x => x.ScopedUserId!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var flatPaths = batch
            .Where(x => x.ScopedUserId == null)
            .Select(x => x.RelativePath)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var referencedPaths = new HashSet<string>(StringComparer.Ordinal);
        if (userIds.Count > 0)
        {
            var scopedRefs = await userManager.Users
                .AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .Select(u => u.AvatarRelativePath)
                .ToListAsync();
            foreach (var r in scopedRefs)
            {
                referencedPaths.Add(r);
            }
        }

        if (flatPaths.Count > 0)
        {
            var flatRefs = await userManager.Users
                .AsNoTracking()
                .Where(u => flatPaths.Contains(u.AvatarRelativePath))
                .Select(u => u.AvatarRelativePath)
                .ToListAsync();
            foreach (var r in flatRefs)
            {
                referencedPaths.Add(r);
            }
        }

        var deleted = 0;
        foreach (var (physicalPath, relativePath, _) in batch)
        {
            if (referencedPaths.Contains(relativePath))
            {
                continue;
            }

            try
            {
                File.Delete(physicalPath);
                chatStorageCleanup.DeleteDerivedImageCachesForFile(relativePath, isVault: false);
                deleted++;
                logger.LogInformation("OrphanAvatarCleanupJob: deleted orphan avatar '{RelativePath}'.", relativePath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "OrphanAvatarCleanupJob: failed to delete '{RelativePath}'.", relativePath);
            }
        }

        return deleted;
    }
}

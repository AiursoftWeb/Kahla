using System.Text.RegularExpressions;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.FileStorage;

public partial class ChatStorageCleanupService(
    FeatureFoldersProvider folders,
    ILogger<ChatStorageCleanupService> logger) : ISingletonDependency
{
    [GeneratedRegex(@"^(.+?)(?:_w\d+(?:_h\d+)?|_h\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CompressedSuffixRegex();

    public static string? NormalizeScopedLogicalPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || Path.IsPathRooted(rawPath))
        {
            return null;
        }

        var normalized = rawPath.Trim().Replace('\\', '/');
        if (normalized.StartsWith('/'))
        {
            return null;
        }

        var segments = normalized.Split('/');
        if (segments.Any(segment =>
                string.IsNullOrWhiteSpace(segment) ||
                segment is "." or ".." ||
                segment.Any(char.IsControl)))
        {
            return null;
        }

        return string.Join('/', segments);
    }

    public void DeleteThreadStorageDirectories(int threadId)
    {
        var id = threadId.ToString();
        DeleteDirectorySafe(Path.Combine(folders.GetVaultFolder(), "chat", id), $"Vault chat/{id}");
        DeleteDirectorySafe(Path.Combine(folders.GetCompressedFolder(), "Vault", "chat", id), $"Compressed/Vault chat/{id}");
        DeleteDirectorySafe(Path.Combine(folders.GetClearExifFolder(), "Vault", "chat", id), $"ClearExif/Vault chat/{id}");
        DeleteDirectorySafe(Path.Combine(folders.GetWorkspaceFolder(), "thread-icons", id), $"Workspace thread-icons/{id}");
        DeleteDirectorySafe(Path.Combine(folders.GetCompressedFolder(), "Workspace", "thread-icons", id), $"Compressed/Workspace thread-icons/{id}");
        DeleteDirectorySafe(Path.Combine(folders.GetClearExifFolder(), "Workspace", "thread-icons", id), $"ClearExif/Workspace thread-icons/{id}");
    }

    public void DeleteDerivedVaultSubdirectory(string relativeSubPath)
    {
        var normalized = NormalizeScopedLogicalPath(relativeSubPath);
        if (normalized == null)
        {
            return;
        }

        var nativeSubPath = normalized.Replace('/', Path.DirectorySeparatorChar);
        DeleteDirectorySafe(Path.Combine(folders.GetCompressedFolder(), "Vault", nativeSubPath), $"Compressed/Vault {normalized}");
        DeleteDirectorySafe(Path.Combine(folders.GetClearExifFolder(), "Vault", nativeSubPath), $"ClearExif/Vault {normalized}");
    }

    public void DeleteDerivedImageCachesForFile(string logicalPath, bool isVault)
    {
        var normalized = NormalizeScopedLogicalPath(logicalPath);
        if (normalized == null)
        {
            return;
        }

        var area = isVault ? "Vault" : "Workspace";
        var nativePath = normalized.Replace('/', Path.DirectorySeparatorChar);

        var clearExifFile = Path.Combine(folders.GetClearExifFolder(), area, nativePath);
        DeleteFileSafe(clearExifFile, $"ClearExif/{area}/{normalized}");

        var dirRelative = Path.GetDirectoryName(nativePath) ?? string.Empty;
        var compressedDir = Path.Combine(folders.GetCompressedFolder(), area, dirRelative);
        if (!Directory.Exists(compressedDir))
        {
            return;
        }

        var stem = Path.GetFileNameWithoutExtension(nativePath);
        var ext = Path.GetExtension(nativePath);
        try
        {
            foreach (var candidate in Directory.EnumerateFiles(compressedDir, $"{stem}_*{ext}"))
            {
                var candidateStem = Path.GetFileNameWithoutExtension(candidate);
                var match = CompressedSuffixRegex().Match(candidateStem);
                if (match.Success && string.Equals(match.Groups[1].Value, stem, StringComparison.Ordinal))
                {
                    DeleteFileSafe(candidate, $"Compressed/{area}/{normalized}");
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to enumerate derived thumbnails for {Area}/{Path}.", area, normalized);
        }
    }

    public int CleanupOrphanDerivedCaches(string areaName, string subFolder, DateTime cutoff)
    {
        var sourceRoot = string.Equals(areaName, "Vault", StringComparison.Ordinal)
            ? folders.GetVaultFolder()
            : folders.GetWorkspaceFolder();
        var deleted = 0;
        deleted += CleanupDerivedTree(
            Path.Combine(folders.GetClearExifFolder(), areaName, subFolder),
            Path.Combine(folders.GetClearExifFolder(), areaName),
            sourceRoot,
            isCompressed: false,
            cutoff);
        deleted += CleanupDerivedTree(
            Path.Combine(folders.GetCompressedFolder(), areaName, subFolder),
            Path.Combine(folders.GetCompressedFolder(), areaName),
            sourceRoot,
            isCompressed: true,
            cutoff);
        return deleted;
    }

    private int CleanupDerivedTree(
        string scanRoot,
        string areaRoot,
        string sourceRoot,
        bool isCompressed,
        DateTime cutoff)
    {
        if (!Directory.Exists(scanRoot))
        {
            return 0;
        }

        return CleanupDerivedDirectoryRecursive(scanRoot, areaRoot, sourceRoot, isCompressed, cutoff, isRoot: true);
    }

    private int CleanupDerivedDirectoryRecursive(
        string currentDir,
        string areaRoot,
        string sourceRoot,
        bool isCompressed,
        DateTime cutoff,
        bool isRoot)
    {
        if (!isRoot)
        {
            var relativeDir = Path.GetRelativePath(areaRoot, currentDir);
            var sourceDir = Path.Combine(sourceRoot, relativeDir);
            if (!Directory.Exists(sourceDir))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(currentDir) < cutoff && !HasAnyRecentFile(currentDir, cutoff))
                    {
                        Directory.Delete(currentDir, recursive: true);
                        return 1;
                    }
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Skipped orphan derived cache directory {Dir}.", currentDir);
                }

                return 0;
            }
        }

        var deleted = 0;
        foreach (var subDir in Directory.EnumerateDirectories(currentDir))
        {
            deleted += CleanupDerivedDirectoryRecursive(subDir, areaRoot, sourceRoot, isCompressed, cutoff, isRoot: false);
        }

        foreach (var file in Directory.EnumerateFiles(currentDir))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) >= cutoff)
                {
                    continue;
                }

                var relative = Path.GetRelativePath(areaRoot, file);
                var sourceRelative = relative;
                if (isCompressed)
                {
                    var ext = Path.GetExtension(relative);
                    var stem = Path.GetFileNameWithoutExtension(relative);
                    var match = CompressedSuffixRegex().Match(stem);
                    if (!match.Success)
                    {
                        continue;
                    }

                    var dir = Path.GetDirectoryName(relative) ?? string.Empty;
                    sourceRelative = Path.Combine(dir, match.Groups[1].Value + ext);
                }

                var sourcePath = Path.Combine(sourceRoot, sourceRelative);
                if (File.Exists(sourcePath))
                {
                    continue;
                }

                File.Delete(file);
                deleted++;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Skipped orphan derived cache file {File}.", file);
            }
        }

        if (!isRoot)
        {
            TryDeleteEmptyDirectory(currentDir, cutoff);
        }

        return deleted;
    }

    public void PruneEmptyDirectories(string root, DateTime cutoff)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        PruneEmptySubdirectoriesRecursive(root, cutoff, isRoot: true);
    }

    private void PruneEmptySubdirectoriesRecursive(string directory, DateTime cutoff, bool isRoot)
    {
        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(directory))
            {
                PruneEmptySubdirectoriesRecursive(subDir, cutoff, isRoot: false);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Skipped enumerating directory {Dir}.", directory);
            return;
        }

        if (!isRoot)
        {
            TryDeleteEmptyDirectory(directory, cutoff);
        }
    }

    private void TryDeleteEmptyDirectory(string dir, DateTime cutoff)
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
            logger.LogDebug(ex, "Skipped pruning directory {Dir}.", dir);
        }
    }

    private static bool HasAnyRecentFile(string directory, DateTime cutoff)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (File.GetLastWriteTimeUtc(file) >= cutoff)
            {
                return true;
            }
        }

        return false;
    }

    private void DeleteFileSafe(string physicalPath, string label)
    {
        if (!File.Exists(physicalPath))
        {
            return;
        }

        try
        {
            File.Delete(physicalPath);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to delete {Label}.", label);
        }
    }

    private void DeleteDirectorySafe(string physicalPath, string label)
    {
        if (!Directory.Exists(physicalPath))
        {
            return;
        }

        try
        {
            Directory.Delete(physicalPath, recursive: true);
            logger.LogInformation("Deleted thread storage directory {Label}.", label);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete thread storage directory {Label}; scheduled cleanup will retry.", label);
        }
    }
}

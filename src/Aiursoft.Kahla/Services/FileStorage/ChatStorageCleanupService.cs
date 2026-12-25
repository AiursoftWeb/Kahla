using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.FileStorage;

public class ChatStorageCleanupService(
    FeatureFoldersProvider folders,
    ILogger<ChatStorageCleanupService> logger) : ISingletonDependency
{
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
        DeleteDirectorySafe(Path.Combine(folders.GetVaultFolder(), "chat", threadId.ToString()), $"Vault chat/{threadId}");
        DeleteDirectorySafe(Path.Combine(folders.GetWorkspaceFolder(), "thread-icons", threadId.ToString()), $"Workspace thread-icons/{threadId}");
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

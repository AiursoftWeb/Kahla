using System.Collections.Concurrent;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.FileStorage;

/// <summary>
/// Enforces per-user rolling 24-hour upload count and byte budgets to prevent single-account
/// disk exhaustion while keeping normal multimedia chat usage frictionless.
/// </summary>
public class UserUploadQuotaService(IConfiguration configuration) : ISingletonDependency
{
    public const int DefaultMaxDailyUploadsPerUser = 500;
    public const long DefaultMaxDailyUploadBytesPerUser = 1024L * 1024 * 1024; // 1 GiB / 24h
    private const int MaxTrackedUsers = 8192;

    private sealed class UserWindow
    {
        public readonly object Lock = new();
        public long WindowStartTickMs;
        public int UploadCount;
        public long UploadBytes;
    }

    private readonly ConcurrentDictionary<string, UserWindow> _windows = new(StringComparer.Ordinal);

    private int MaxDailyUploads =>
        Math.Max(1, configuration.GetValue<int?>("Storage:UploadPolicy:MaxDailyUploadsPerUser") ?? DefaultMaxDailyUploadsPerUser);

    private long MaxDailyBytes =>
        Math.Max(1024 * 1024, configuration.GetValue<long?>("Storage:UploadPolicy:MaxDailyUploadBytesPerUser") ?? DefaultMaxDailyUploadBytesPerUser);

    public bool CanStartUpload(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return true;
        }

        if (!_windows.TryGetValue(userId, out var window))
        {
            return true;
        }

        var now = Environment.TickCount64;
        lock (window.Lock)
        {
            ResetIfExpiredLocked(window, now);
            return window.UploadCount < MaxDailyUploads && window.UploadBytes < MaxDailyBytes;
        }
    }

    public bool TryConsumeUpload(string userId, long bytes)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return true;
        }

        if (_windows.Count >= MaxTrackedUsers && !_windows.ContainsKey(userId))
        {
            var removed = 0;
            foreach (var key in _windows.Keys)
            {
                if (_windows.TryRemove(key, out _) && ++removed >= 512)
                {
                    break;
                }
            }
        }

        var now = Environment.TickCount64;
        var window = _windows.GetOrAdd(userId, _ => new UserWindow { WindowStartTickMs = now });
        lock (window.Lock)
        {
            ResetIfExpiredLocked(window, now);
            if (window.UploadCount + 1 > MaxDailyUploads || window.UploadBytes + Math.Max(0, bytes) > MaxDailyBytes)
            {
                return false;
            }

            window.UploadCount++;
            window.UploadBytes += Math.Max(0, bytes);
            return true;
        }
    }

    private static void ResetIfExpiredLocked(UserWindow window, long nowTickMs)
    {
        const long dayMs = 24L * 60 * 60 * 1000;
        if (nowTickMs - window.WindowStartTickMs >= dayMs)
        {
            window.WindowStartTickMs = nowTickMs;
            window.UploadCount = 0;
            window.UploadBytes = 0;
        }
    }
}

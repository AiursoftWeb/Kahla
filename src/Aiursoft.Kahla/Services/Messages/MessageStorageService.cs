using System.Collections.Concurrent;
using Aiursoft.ArrayDb.Partitions;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.Messages;

public sealed record MessageHeadSnapshot(string Preview, DateTime SendTime, string SenderId);

public sealed record ThreadHeadInfo(int TotalCount, MessageHeadSnapshot? LastMessage);

public class MessageStorageService : ISingletonDependency, IAsyncDisposable, IDisposable
{
    public const string DatabaseName = "kahla";
    public const int MaxReadTake = 200;
    public const int MaxHeadCacheEntries = 4096;

    private readonly string _storageDirectory;
    private readonly PartitionedObjectBucket<MessageInDatabaseEntity, int> _bucket;
    private readonly ConcurrentDictionary<int, byte> _existingPartitions = new();
    private readonly ConcurrentDictionary<int, ThreadHeadInfo> _headCache = new();
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _threadLocks = new();
    private readonly ILogger<MessageStorageService> _logger;
    private int _disposed;

    public MessageStorageService(
        StorageRootPathProvider storageRootPathProvider,
        ILogger<MessageStorageService> logger)
    {
        _logger = logger;
        _storageDirectory = Path.Combine(storageRootPathProvider.GetStorageRootPath(), "MessagesDbFiles");
        Directory.CreateDirectory(_storageDirectory);

        DiscoverExistingPartitions();

        _bucket = new PartitionedObjectBucket<MessageInDatabaseEntity, int>(
            databaseName: DatabaseName,
            databaseDirectory: _storageDirectory,
            initialSizeIfNotExists: 64 * 1024,
            cachePageSize: 64 * 1024,
            maxCachedPagesCount: 4,
            hotCacheItems: 2,
            maxOpenPartitions: 256);
    }

    public string StorageDirectory => _storageDirectory;

    public IReadOnlyCollection<int> GetExistingPartitionIds() => _existingPartitions.Keys.ToArray();

    private void DiscoverExistingPartitions()
    {
        const string prefix = DatabaseName + "_";
        const string suffix = "_structure.dat";
        foreach (var file in Directory.GetFiles(_storageDirectory, $"{prefix}*{suffix}"))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Length <= prefix.Length + suffix.Length)
            {
                continue;
            }

            var idText = fileName.Substring(prefix.Length, fileName.Length - prefix.Length - suffix.Length);
            if (int.TryParse(idText, out var threadId))
            {
                _existingPartitions[threadId] = 1;
            }
        }
    }

    private SemaphoreSlim GetThreadLock(int threadId) =>
        _threadLocks.GetOrAdd(threadId, _ => new SemaphoreSlim(1, 1));

    private void SetHeadCache(int threadId, ThreadHeadInfo info)
    {
        if (_headCache.Count >= MaxHeadCacheEntries && !_headCache.ContainsKey(threadId))
        {
            var removed = 0;
            foreach (var key in _headCache.Keys)
            {
                if (_headCache.TryRemove(key, out _) && ++removed >= 512)
                {
                    break;
                }
            }
        }

        _headCache[threadId] = info;
    }

    public ThreadHeadInfo? TryGetCachedThreadHead(int threadId)
    {
        if (!_existingPartitions.ContainsKey(threadId))
        {
            return new ThreadHeadInfo(0, null);
        }

        return _headCache.TryGetValue(threadId, out var cached) ? cached : null;
    }

    public ThreadHeadInfo GetThreadHead(int threadId)
    {
        if (!_existingPartitions.ContainsKey(threadId))
        {
            return new ThreadHeadInfo(0, null);
        }

        if (_headCache.TryGetValue(threadId, out var cached))
        {
            return cached;
        }

        var count = _bucket.Count(threadId);
        if (count <= 0)
        {
            var empty = new ThreadHeadInfo(0, null);
            SetHeadCache(threadId, empty);
            return empty;
        }

        var last = _bucket.Read(threadId, count - 1);
        var info = new ThreadHeadInfo(
            count,
            new MessageHeadSnapshot(last.GetPreview(), last.GetSendTimeUtc(), last.GetSenderId()));
        SetHeadCache(threadId, info);
        return info;
    }

    public int GetCount(int threadId) => GetThreadHead(threadId).TotalCount;

    public async Task<(int StartOffset, int TotalCount)> AppendAsync(
        int threadId,
        MessageInDatabaseEntity[] entities,
        CancellationToken cancellationToken = default)
    {
        if (entities.Length == 0)
        {
            var current = GetCount(threadId);
            return (current, current);
        }

        var threadLock = GetThreadLock(threadId);
        await threadLock.WaitAsync(cancellationToken);
        try
        {
            var startOffset = _existingPartitions.ContainsKey(threadId) ? _bucket.Count(threadId) : 0;
            _bucket.Add(entities);
            _existingPartitions[threadId] = 1;

            var totalCount = startOffset + entities.Length;
            var last = entities[^1];
            SetHeadCache(threadId, new ThreadHeadInfo(
                totalCount,
                new MessageHeadSnapshot(last.GetPreview(), last.GetSendTimeUtc(), last.GetSenderId())));

            return (startOffset, totalCount);
        }
        finally
        {
            threadLock.Release();
            if (!_existingPartitions.ContainsKey(threadId))
            {
                _threadLocks.TryRemove(KeyValuePair.Create(threadId, threadLock));
            }
        }
    }

    public (int StartOffset, int TotalCount, MessageInDatabaseEntity[] Items) ReadRange(
        int threadId,
        int start,
        int take)
    {
        var clampedTake = Math.Clamp(take, 0, MaxReadTake);
        if (!_existingPartitions.ContainsKey(threadId))
        {
            return (0, 0, []);
        }

        var totalCount = _bucket.Count(threadId);
        var clampedStart = Math.Clamp(start, 0, totalCount);
        var actualTake = Math.Min(clampedTake, totalCount - clampedStart);
        if (actualTake <= 0)
        {
            return (clampedStart, totalCount, []);
        }

        var items = _bucket.ReadBulk(threadId, clampedStart, actualTake);
        return (clampedStart, totalCount, items);
    }

    public (int StartOffset, int TotalCount, MessageInDatabaseEntity[] Items) ReadTail(
        int threadId,
        int take)
    {
        var clampedTake = Math.Clamp(take, 0, MaxReadTake);
        if (!_existingPartitions.ContainsKey(threadId))
        {
            return (0, 0, []);
        }

        var totalCount = _bucket.Count(threadId);
        var start = Math.Max(0, totalCount - clampedTake);
        var actualTake = totalCount - start;
        if (actualTake <= 0)
        {
            return (totalCount, totalCount, []);
        }

        var items = _bucket.ReadBulk(threadId, start, actualTake);
        return (start, totalCount, items);
    }

    public async Task DeleteThreadPartitionAsync(int threadId)
    {
        var threadLock = GetThreadLock(threadId);
        await threadLock.WaitAsync();
        try
        {
            _headCache.TryRemove(threadId, out _);
            if (!_existingPartitions.TryRemove(threadId, out _))
            {
                return;
            }

            try
            {
                await _bucket.DeletePartitionAsync(threadId);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogDebug(ex, "ArrayDb partition for thread {ThreadId} was already absent during deletion.", threadId);
            }
        }
        finally
        {
            threadLock.Release();
            if (!_existingPartitions.ContainsKey(threadId))
            {
                _threadLocks.TryRemove(KeyValuePair.Create(threadId, threadLock));
            }
        }
    }

    public async Task SyncAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _bucket.SyncAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await _bucket.SyncAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to flush ArrayDb message partitions during shutdown.");
        }

        await _bucket.DisposeAsync();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

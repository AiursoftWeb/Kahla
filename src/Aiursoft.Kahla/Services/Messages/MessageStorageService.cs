using System.Collections.Concurrent;
using Aiursoft.ArrayDb.Partitions;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.Messages;

public sealed record MessageHeadSnapshot(string Preview, DateTime SendTime, string SenderId);

public sealed record ThreadHeadInfo(int TotalCount, MessageHeadSnapshot? LastMessage);

public sealed record AppendCommitOutcome(int Offset, MessageInDatabaseEntity Entity, bool WasDeduplicated);

public sealed record AppendBatchResult(
    int StartOffset,
    int TotalCount,
    List<AppendCommitOutcome> Outcomes,
    int NewlyAppendedCount,
    int DeduplicatedCount);

public class MessageStorageService : ISingletonDependency, IAsyncDisposable, IDisposable
{
    public const string DatabaseName = "kahla";
    public const int MaxReadTake = 200;
    public const int MaxHeadCacheEntries = 4096;
    public const int MaxRecentIdsPerThread = 128;
    public const int MaxIdempotencyThreads = 2048;
    public const int LockStripeCount = 256;
    public const int DefaultMaxOpenPartitions = 256;

    private readonly record struct IdempotencyKey(Guid MessageId, string SenderId);

    private sealed class ThreadIdempotencyRing(int capacity)
    {
        private readonly Dictionary<IdempotencyKey, int> _map = new(capacity);
        private readonly Queue<IdempotencyKey> _order = new(capacity);

        public bool TryGetOffset(Guid messageId, string senderId, out int offset) =>
            _map.TryGetValue(new IdempotencyKey(messageId, senderId), out offset);

        public void Record(Guid messageId, string senderId, int offset)
        {
            var key = new IdempotencyKey(messageId, senderId);
            if (_map.ContainsKey(key))
            {
                _map[key] = offset;
                return;
            }

            while (_order.Count >= capacity)
            {
                var oldest = _order.Dequeue();
                _map.Remove(oldest);
            }

            _order.Enqueue(key);
            _map[key] = offset;
        }
    }

    private readonly string _storageDirectory;
    private readonly PartitionedObjectBucket<MessageInDatabaseEntity, int> _bucket;
    private readonly ConcurrentDictionary<int, byte> _existingPartitions = new();
    private readonly ConcurrentDictionary<int, ThreadHeadInfo> _headCache = new();
    private readonly ConcurrentDictionary<int, ThreadIdempotencyRing> _recentIds = new();
    private readonly SemaphoreSlim[] _threadLocks = Enumerable.Range(0, LockStripeCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly ILogger<MessageStorageService> _logger;
    private int _disposed;

    public MessageStorageService(
        StorageRootPathProvider storageRootPathProvider,
        IConfiguration configuration,
        ILogger<MessageStorageService> logger)
    {
        _logger = logger;
        _storageDirectory = Path.Combine(storageRootPathProvider.GetStorageRootPath(), "MessagesDbFiles");
        Directory.CreateDirectory(_storageDirectory);

        DiscoverExistingPartitions();

        var configuredMaxOpen = configuration.GetValue<int?>("MessageStorage:MaxOpenPartitions");
        MaxOpenPartitions = Math.Clamp(configuredMaxOpen ?? DefaultMaxOpenPartitions, 16, 2048);

        _bucket = new PartitionedObjectBucket<MessageInDatabaseEntity, int>(
            databaseName: DatabaseName,
            databaseDirectory: _storageDirectory,
            initialSizeIfNotExists: 64 * 1024,
            cachePageSize: 64 * 1024,
            maxCachedPagesCount: 4,
            hotCacheItems: 2,
            maxOpenPartitions: MaxOpenPartitions);
    }

    public int MaxOpenPartitions { get; }

    public int OpenPartitionsCount => _bucket.OpenPartitionsCount;

    public string StorageDirectory => _storageDirectory;

    public void EvictHeadCacheEntry(int threadId) => _headCache.TryRemove(threadId, out _);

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
        _threadLocks[(threadId & 0x7FFFFFFF) % LockStripeCount];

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

    private ThreadIdempotencyRing GetOrWarmIdempotencyRingLocked(int threadId)
    {
        if (_recentIds.TryGetValue(threadId, out var existing))
        {
            return existing;
        }

        if (_recentIds.Count >= MaxIdempotencyThreads)
        {
            var removed = 0;
            foreach (var key in _recentIds.Keys)
            {
                if (key == threadId)
                {
                    continue;
                }

                if (_recentIds.TryRemove(key, out _) && ++removed >= 256)
                {
                    break;
                }
            }
        }

        var ring = new ThreadIdempotencyRing(MaxRecentIdsPerThread);
        if (_existingPartitions.ContainsKey(threadId))
        {
            var total = _bucket.Count(threadId);
            if (total > 0)
            {
                var warmStart = Math.Max(0, total - MaxRecentIdsPerThread);
                var warmTake = total - warmStart;
                var tailItems = _bucket.ReadBulk(threadId, warmStart, warmTake);
                for (var i = 0; i < tailItems.Length; i++)
                {
                    var item = tailItems[i];
                    ring.Record(item.MessageId, item.GetSenderId(), warmStart + i);
                }
            }
        }

        _recentIds[threadId] = ring;
        return ring;
    }

    public async Task<AppendBatchResult> AppendIdempotentAsync(
        int threadId,
        string senderId,
        MessageInDatabaseEntity[] entities,
        CancellationToken cancellationToken = default)
    {
        if (entities.Length == 0)
        {
            var current = GetCount(threadId);
            return new AppendBatchResult(current, current, [], 0, 0);
        }

        var threadLock = GetThreadLock(threadId);
        await threadLock.WaitAsync(cancellationToken);
        try
        {
            var ring = GetOrWarmIdempotencyRingLocked(threadId);
            var baseOffset = _existingPartitions.ContainsKey(threadId) ? _bucket.Count(threadId) : 0;
            var toAppend = new List<MessageInDatabaseEntity>(entities.Length);
            var batchSeen = new Dictionary<Guid, (int Offset, MessageInDatabaseEntity Entity)>();
            var outcomes = new List<AppendCommitOutcome>(entities.Length);
            var nextOffset = baseOffset;

            foreach (var entity in entities)
            {
                if (ring.TryGetOffset(entity.MessageId, senderId, out var existingOffset) &&
                    existingOffset >= 0 &&
                    existingOffset < baseOffset)
                {
                    var existingEntity = _bucket.Read(threadId, existingOffset);
                    if (existingEntity.MessageId == entity.MessageId && existingEntity.GetSenderId() == senderId)
                    {
                        outcomes.Add(new AppendCommitOutcome(existingOffset, existingEntity, WasDeduplicated: true));
                        continue;
                    }
                }

                if (batchSeen.TryGetValue(entity.MessageId, out var inBatch))
                {
                    outcomes.Add(new AppendCommitOutcome(inBatch.Offset, inBatch.Entity, WasDeduplicated: true));
                    continue;
                }

                var assignedOffset = nextOffset++;
                toAppend.Add(entity);
                batchSeen[entity.MessageId] = (assignedOffset, entity);
                outcomes.Add(new AppendCommitOutcome(assignedOffset, entity, WasDeduplicated: false));
            }

            if (toAppend.Count > 0)
            {
                _bucket.Add(toAppend.ToArray());
                _existingPartitions[threadId] = 1;

                foreach (var outcome in outcomes)
                {
                    if (!outcome.WasDeduplicated)
                    {
                        ring.Record(outcome.Entity.MessageId, senderId, outcome.Offset);
                    }
                }

                var last = toAppend[^1];
                SetHeadCache(threadId, new ThreadHeadInfo(
                    nextOffset,
                    new MessageHeadSnapshot(last.GetPreview(), last.GetSendTimeUtc(), last.GetSenderId())));
            }

            var startOffset = outcomes.Count > 0 ? outcomes.Min(o => o.Offset) : nextOffset;
            return new AppendBatchResult(
                startOffset,
                nextOffset,
                outcomes,
                toAppend.Count,
                outcomes.Count - toAppend.Count);
        }
        finally
        {
            threadLock.Release();
        }
    }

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

            if (_recentIds.TryGetValue(threadId, out var ring))
            {
                for (var i = 0; i < entities.Length; i++)
                {
                    var item = entities[i];
                    ring.Record(item.MessageId, item.GetSenderId(), startOffset + i);
                }
            }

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
            _recentIds.TryRemove(threadId, out _);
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
        foreach (var stripe in _threadLocks)
        {
            stripe.Dispose();
        }
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.MySql;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaPerfCapstoneTests
{
    private static MessageStorageService CreateStorageService(string rootDir)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Path"] = rootDir
            })
            .Build();
        return new MessageStorageService(
            new StorageRootPathProvider(configuration),
            configuration,
            NullLogger<MessageStorageService>.Instance);
    }

    private static MessageInDatabaseEntity CreateMessage(int threadId, string senderId, string content, Guid? messageId = null)
    {
        return new MessageInDatabaseEntity
        {
            PartitionId = threadId,
            MessageId = messageId ?? Guid.NewGuid(),
            SenderIdBytes = MessageInDatabaseEntity.EncodeSenderId(senderId),
            SendTime = DateTime.UtcNow,
            Flags = 0,
            PreviewBytes = MessageInDatabaseEntity.EncodePreview(content),
            Content = content,
            AtsStored = string.Empty
        };
    }

    [TestMethod]
    public async Task MessageStorageService_ArrayDb1006_SingleLeaseReadAndNonExistentPartitionSafety()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kahla-capstone-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            await using (var storage = CreateStorageService(tempRoot))
            {
                var emptyRange = storage.ReadRange(999, 0, 50);
                var emptyTail = storage.ReadTail(999, 50);
                var emptyHead = storage.GetThreadHead(999);

                Assert.AreEqual(0, emptyRange.StartOffset);
                Assert.AreEqual(0, emptyRange.TotalCount);
                Assert.AreEqual(0, emptyRange.Items.Length);
                Assert.AreEqual(0, emptyTail.StartOffset);
                Assert.AreEqual(0, emptyTail.TotalCount);
                Assert.AreEqual(0, emptyTail.Items.Length);
                Assert.AreEqual(0, emptyHead.TotalCount);
                Assert.IsNull(emptyHead.LastMessage);
                Assert.AreEqual(0, storage.OpenPartitionsCount);
                Assert.AreEqual(0, Directory.GetFiles(storage.StorageDirectory).Length);

                const int threadId = 42;
                const string senderId = "user-alpha";
                var replayedId = Guid.NewGuid();
                var batch = Enumerable.Range(0, 5)
                    .Select(i => CreateMessage(threadId, senderId, $"msg-{i}", i == 4 ? replayedId : null))
                    .ToArray();

                var idempotentAppend = await storage.AppendIdempotentAsync(threadId, senderId, batch);
                Assert.AreEqual(0, idempotentAppend.StartOffset);
                Assert.AreEqual(5, idempotentAppend.TotalCount);
                Assert.AreEqual(5, idempotentAppend.NewlyAppendedCount);
                Assert.AreEqual(0, idempotentAppend.DeduplicatedCount);

                var extraAppend = await storage.AppendAsync(threadId,
                [
                    CreateMessage(threadId, senderId, "msg-5"),
                    CreateMessage(threadId, senderId, "msg-6")
                ]);
                Assert.AreEqual(5, extraAppend.StartOffset);
                Assert.AreEqual(7, extraAppend.TotalCount);

                var negStartRange = storage.ReadRange(threadId, -10, 3);
                Assert.AreEqual(0, negStartRange.StartOffset);
                Assert.AreEqual(7, negStartRange.TotalCount);
                CollectionAssert.AreEqual(new[] { "msg-0", "msg-1", "msg-2" }, negStartRange.Items.Select(x => x.Content).ToArray());

                var beyondEndRange = storage.ReadRange(threadId, 99, 10);
                Assert.AreEqual(7, beyondEndRange.StartOffset);
                Assert.AreEqual(7, beyondEndRange.TotalCount);
                Assert.AreEqual(0, beyondEndRange.Items.Length);

                var zeroTakeRange = storage.ReadRange(threadId, 1, 0);
                Assert.AreEqual(1, zeroTakeRange.StartOffset);
                Assert.AreEqual(7, zeroTakeRange.TotalCount);
                Assert.AreEqual(0, zeroTakeRange.Items.Length);

                var clampedRange = storage.ReadRange(threadId, 0, MessageStorageService.MaxReadTake + 50);
                Assert.AreEqual(0, clampedRange.StartOffset);
                Assert.AreEqual(7, clampedRange.TotalCount);
                Assert.AreEqual(7, clampedRange.Items.Length);

                var tail = storage.ReadTail(threadId, 3);
                Assert.AreEqual(4, tail.StartOffset);
                Assert.AreEqual(7, tail.TotalCount);
                CollectionAssert.AreEqual(new[] { "msg-4", "msg-5", "msg-6" }, tail.Items.Select(x => x.Content).ToArray());

                var zeroTail = storage.ReadTail(threadId, 0);
                Assert.AreEqual(7, zeroTail.StartOffset);
                Assert.AreEqual(7, zeroTail.TotalCount);
                Assert.AreEqual(0, zeroTail.Items.Length);

                var oversizedTail = storage.ReadTail(threadId, MessageStorageService.MaxReadTake + 50);
                Assert.AreEqual(0, oversizedTail.StartOffset);
                Assert.AreEqual(7, oversizedTail.TotalCount);
                Assert.AreEqual(7, oversizedTail.Items.Length);

                storage.EvictHeadCacheEntry(threadId);
                var head = storage.GetThreadHead(threadId);
                Assert.AreEqual(7, head.TotalCount);
                Assert.IsNotNull(head.LastMessage);
                Assert.AreEqual("msg-6", head.LastMessage.Preview);
                Assert.AreEqual(senderId, head.LastMessage.SenderId);

                await storage.SyncAsync();
            }

            // Cold restart verifies GetOrWarmIdempotencyRingLocked warms via single-lease ReadTail and deduplicates replays.
            await using (var restarted = CreateStorageService(tempRoot))
            {
                const int threadId = 42;
                const string senderId = "user-alpha";
                var existingMsg = restarted.ReadRange(threadId, 4, 1).Items.Single();

                var replay = await restarted.AppendIdempotentAsync(
                    threadId,
                    senderId,
                    [CreateMessage(threadId, senderId, "msg-4-replayed", existingMsg.MessageId)]);
                Assert.AreEqual(4, replay.StartOffset);
                Assert.AreEqual(7, replay.TotalCount);
                Assert.AreEqual(0, replay.NewlyAppendedCount);
                Assert.AreEqual(1, replay.DeduplicatedCount);
                Assert.IsTrue(replay.Outcomes.Single().WasDeduplicated);
                Assert.AreEqual("msg-4", replay.Outcomes.Single().Entity.Content);

                var headAfterRestart = restarted.GetThreadHead(threadId);
                Assert.AreEqual(7, headAfterRestart.TotalCount);
                Assert.IsNotNull(headAfterRestart.LastMessage);
                Assert.AreEqual("msg-6", headAfterRestart.LastMessage.Preview);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public void EfCoreModel_HasPerformanceCompositeIndexes_ForSqliteAndMySql()
    {
        var mySqlOptions = new DbContextOptionsBuilder<MySqlContext>()
            .UseMySql("Server=localhost;Database=test;Uid=root;Pwd=password;", new MySqlServerVersion(new Version(8, 0, 31)))
            .Options;
        using (var mySqlContext = new MySqlContext(mySqlOptions))
        {
            Assert.IsFalse(mySqlContext.Database.HasPendingModelChanges());
            AssertCompositeIndexes(mySqlContext);
        }

        using var sqliteConnection = new SqliteConnection("DataSource=:memory:");
        sqliteConnection.Open();
        var sqliteOptions = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(sqliteConnection)
            .Options;
        using var sqliteContext = new SqliteContext(sqliteOptions);
        Assert.IsFalse(sqliteContext.Database.HasPendingModelChanges());
        AssertCompositeIndexes(sqliteContext);

        sqliteContext.Database.Migrate();
        using var cmd = sqliteConnection.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND name IN ('IX_UserThreadRelations_ThreadId_JoinTime', 'IX_ChatThreads_IsDirectMessage_AllowSearchByName');";
        var foundIndexes = new HashSet<string>(StringComparer.Ordinal);
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                foundIndexes.Add(reader.GetString(0));
            }
        }

        Assert.IsTrue(foundIndexes.Contains("IX_UserThreadRelations_ThreadId_JoinTime"));
        Assert.IsTrue(foundIndexes.Contains("IX_ChatThreads_IsDirectMessage_AllowSearchByName"));
    }

    private static void AssertCompositeIndexes(TemplateDbContext context)
    {
        var relationEntity = context.Model.FindEntityType(typeof(UserThreadRelation));
        Assert.IsNotNull(relationEntity);
        var hasRelationIndex = relationEntity.GetIndexes().Any(idx =>
            idx.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(UserThreadRelation.ThreadId), nameof(UserThreadRelation.JoinTime) }));
        Assert.IsTrue(hasRelationIndex, $"Missing (ThreadId, JoinTime) index on {context.GetType().Name}.");

        var threadEntity = context.Model.FindEntityType(typeof(ChatThread));
        Assert.IsNotNull(threadEntity);
        var hasThreadIndex = threadEntity.GetIndexes().Any(idx =>
            idx.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(ChatThread.IsDirectMessage), nameof(ChatThread.AllowSearchByName) }));
        Assert.IsTrue(hasThreadIndex, $"Missing (IsDirectMessage, AllowSearchByName) index on {context.GetType().Name}.");
    }
}

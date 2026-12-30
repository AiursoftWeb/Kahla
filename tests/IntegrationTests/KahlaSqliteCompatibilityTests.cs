using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.DbTools;
using Aiursoft.DbTools.Switchable;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.InMemory;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Sqlite;
using Aiursoft.WebTools.Abstractions.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using static Aiursoft.WebTools.Extends;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

/// <summary>
/// Boots the full ASP.NET Core Kahla host against a real SQLite database (with EF Core SQLite
/// SQL translation, migrations, and WAL mode) to guard against queries that pass on InMemory/MySQL
/// but fail on SQLite (such as correlated subqueries requiring SQL APPLY).
/// </summary>
[TestClass]
public class KahlaSqliteCompatibilityTests : TestBase
{
    private string? _sqliteDir;
    private string? _sqliteDbPath;

    private sealed class SqliteStartup : IWebStartup
    {
        private readonly Startup _inner = new();

        public void ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
        {
            _inner.ConfigureServices(configuration, environment, services);

            var toRemove = services
                .Where(d =>
                    d.ServiceType == typeof(TemplateDbContext) ||
                    d.ServiceType == typeof(InMemoryContext) ||
                    d.ServiceType == typeof(DbContextOptions<InMemoryContext>) ||
                    d.ServiceType == typeof(DbContextOptions) ||
                    d.ServiceType == typeof(SupportedDatabaseType<TemplateDbContext>) ||
                    (d.ServiceType.IsGenericType &&
                     d.ServiceType.GenericTypeArguments.Contains(typeof(InMemoryContext))))
                .ToList();
            foreach (var descriptor in toRemove)
            {
                services.Remove(descriptor);
            }

            var (connectionString, _, allowCache) = configuration.GetDbSettings();
            services.AddSwitchableRelationalDatabase(
                dbType: "Sqlite",
                connectionString: connectionString,
                supportedDbs:
                [
                    new SqliteSupportedDb(allowCache: allowCache, splitQuery: true)
                ]);
        }

        public void Configure(WebApplication app) => _inner.Configure(app);
    }

    protected override async Task<IHost> CreateHostAsync(string[] arguments, int port)
    {
        _sqliteDir = Directory.CreateTempSubdirectory("KahlaSqliteTests-").FullName;
        _sqliteDbPath = Path.Combine(_sqliteDir, "kahla-test.db");
        return await AppAsync<SqliteStartup>(
            [
                ..arguments,
                "ConnectionStrings:DbType=Sqlite",
                "ConnectionStrings:AllowCache=False",
                $"ConnectionStrings:DefaultConnection=DataSource={_sqliteDbPath}"
            ],
            port: port);
    }

    public override async Task CleanServer()
    {
        try
        {
            await base.CleanServer();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (_sqliteDir != null && Directory.Exists(_sqliteDir))
            {
                Directory.Delete(_sqliteDir, recursive: true);
            }
        }
    }

    private sealed class UserSession(HttpClient client, string userId) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public string UserId { get; } = userId;

        public void Dispose() => Client.Dispose();
    }

    private async Task<UserSession> CreateUserSessionAsync(string prefix)
    {
        var cookies = new CookieContainer();
        var handler = new HttpClientHandler
        {
            CookieContainer = cookies,
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler) { BaseAddress = Http.BaseAddress };

        var tokenPage = await client.GetAsync("/Account/Register");
        tokenPage.EnsureSuccessStatusCode();
        var html = await tokenPage.Content.ReadAsStringAsync();
        var tokenMatch = Regex.Match(html, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(tokenMatch.Success, "Missing CSRF token on /Account/Register");

        var userName = $"{prefix}-{Guid.NewGuid():N}"[..20];
        var email = $"{userName}@aiursoft.com";
        const string password = "Test-Password-123";

        var register = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password,
            ["ConfirmPassword"] = password,
            ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, register.StatusCode);
        await AcceptCurrentLegalTermsAsync(client);

        var meResp = await client.GetAsync("/api/session/me");
        meResp.EnsureSuccessStatusCode();
        var meJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await meResp.Content.ReadAsStringAsync())!;
        var userId = meJson["id"]!.ToString()!;
        return new UserSession(client, userId);
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response) where T : AiurResponse
    {
        var raw = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, $"Expected 2xx success but got {(int)response.StatusCode}: {raw}");
        var parsed = JsonConvert.DeserializeObject<T>(raw);
        Assert.IsNotNull(parsed, $"Failed to deserialize AiurProtocol response: {raw}");
        return parsed;
    }

    [TestMethod]
    public async Task SqliteGroupThreadsAndUserProfileCollageAvatarsWorkEndToEnd()
    {
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            Assert.IsTrue(db.Database.IsSqlite(), "Integration test must run on real SQLite.");
        }

        using var alice = await CreateUserSessionAsync("sqla");
        using var bob = await CreateUserSessionAsync("sqlb");
        var extraSessions = new List<UserSession>();
        try
        {
            for (var i = 0; i < 9; i++)
            {
                extraSessions.Add(await CreateUserSessionAsync($"sqlm{i}"));
            }

            // Give Alice a distinct avatar path so we can verify owner-first collage ordering.
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                var aliceEntity = await db.Users.SingleAsync(u => u.Id == alice.UserId);
                aliceEntity.AvatarRelativePath = "avatar/sqlite-owner-first.jpg";
                await db.SaveChangesAsync();
            }

            // Alice creates a direct-join group (default icon -> triggers 9-grid collage).
            var createResp = await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "SQLite Collage Test Group",
                AllowDirectJoinWithoutInvitation = true,
                AllowSearchByName = true,
                AllowMembersEnlistAllMembers = true
            });
            var createdGroup = await ReadProtocolAsync<ThreadDetailResponse>(createResp);
            Assert.IsTrue(createdGroup.Code is Code.ResultShown or Code.JobDone);
            var groupId = createdGroup.Id;

            // Bob and 9 additional members join -> 11 total members (> 9 collage cap).
            var bobJoin = await ReadProtocolAsync<AiurResponse>(await bob.Client.PostAsync($"/api/threads/{groupId}/join", null));
            Assert.AreEqual(Code.JobDone, bobJoin.Code);
            foreach (var member in extraSessions)
            {
                var joinResp = await ReadProtocolAsync<AiurResponse>(await member.Client.PostAsync($"/api/threads/{groupId}/join", null));
                Assert.AreEqual(Code.JobDone, joinResp.Code);
            }

            // Also create a DM between Alice and Bob so GET /api/threads exercises DM + group together.
            var dmResp = await ReadProtocolAsync<ThreadDetailResponse>(await alice.Client.PostAsync($"/api/threads/direct/{bob.UserId}", null));
            Assert.IsTrue(dmResp.Code is Code.JobDone or Code.ResultShown);

            // Force cold cache so GET /api/threads MUST hit the SQLite coldCollageIds query path.
            var memberCache = GetService<ThreadMemberCacheService>();
            memberCache.Invalidate(groupId);

            // Previously threw SQLite 500: "Translating this query requires the SQL APPLY operation".
            var bobThreads = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(await bob.Client.GetAsync("/api/threads"));
            Assert.AreEqual(Code.ResultShown, bobThreads.Code);
            Assert.IsNotNull(bobThreads.Items);
            var bobGroupSummary = bobThreads.Items.Single(t => t.Id == groupId);
            Assert.AreEqual(11, bobGroupSummary.MemberCount);
            Assert.HasCount(9, bobGroupSummary.MemberAvatarUrls);
            StringAssert.Contains(bobGroupSummary.MemberAvatarUrls[0], "sqlite-owner-first.jpg");

            // Also verify Alice's GET /api/threads on cold cache.
            memberCache.Invalidate(groupId);
            var aliceThreads = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(await alice.Client.GetAsync("/api/threads"));
            Assert.AreEqual(Code.ResultShown, aliceThreads.Code);
            Assert.IsNotNull(aliceThreads.Items);
            var aliceGroupSummary = aliceThreads.Items.Single(t => t.Id == groupId);
            Assert.AreEqual(11, aliceGroupSummary.MemberCount);
            Assert.HasCount(9, aliceGroupSummary.MemberAvatarUrls);
            StringAssert.Contains(aliceGroupSummary.MemberAvatarUrls[0], "sqlite-owner-first.jpg");

            // Previously threw SQLite 500 in UsersApiController.GetUser common-groups collage query.
            var profile = await ReadProtocolAsync<UserProfileResponse>(await bob.Client.GetAsync($"/api/users/{alice.UserId}"));
            Assert.AreEqual(Code.ResultShown, profile.Code);
            var commonGroup = profile.CommonGroups.Single(g => g.Id == groupId);
            Assert.AreEqual(11, commonGroup.MemberCount);
            Assert.HasCount(9, commonGroup.MemberAvatarUrls);
            StringAssert.Contains(commonGroup.MemberAvatarUrls[0], "sqlite-owner-first.jpg");

            // Verify detail, paged member listing, and group search also execute cleanly on SQLite.
            var detail = await ReadProtocolAsync<ThreadDetailResponse>(await bob.Client.GetAsync($"/api/threads/{groupId}"));
            Assert.AreEqual(Code.ResultShown, detail.Code);
            Assert.HasCount(9, detail.MemberAvatarUrls);

            var membersPage = await ReadProtocolAsync<AiurCollection<ThreadMemberView>>(
                await bob.Client.GetAsync($"/api/threads/{groupId}/members?skip=0&take=20"));
            Assert.AreEqual(Code.ResultShown, membersPage.Code);
            Assert.IsNotNull(membersPage.Items);
            Assert.HasCount(11, membersPage.Items);

            var search = await ReadProtocolAsync<SearchResponse>(await bob.Client.GetAsync("/api/search?query=SQLite"));
            Assert.AreEqual(Code.ResultShown, search.Code);
            Assert.IsTrue(search.Threads.Any(t => t.Id == groupId));
        }
        finally
        {
            foreach (var session in extraSessions)
            {
                session.Dispose();
            }
        }
    }

    [TestMethod]
    public async Task SqliteLoadGroupCollageMembersMatchesBetweenBatchedAndPerThreadPaths()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        Assert.IsTrue(db.Database.IsSqlite(), "Integration test must run on real SQLite.");

        // Seed 11 users and two groups (one with an explicit owner, one ownerless) directly in SQLite.
        var baseTime = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var users = new List<User>();
        for (var i = 0; i < 11; i++)
        {
            var user = new User
            {
                Id = $"sqlite-collage-user-{i:D2}",
                UserName = $"sqlite_u_{i:D2}",
                NormalizedUserName = $"SQLITE_U_{i:D2}",
                Email = $"sqlite_u_{i:D2}@aiursoft.com",
                NormalizedEmail = $"SQLITE_U_{i:D2}@AIURSOFT.COM",
                DisplayName = $"SQLite User {i:D2}",
                AvatarRelativePath = $"avatar/user-{i:D2}.jpg",
                CreationTime = baseTime.AddMinutes(i)
            };
            users.Add(user);
            db.Users.Add(user);
        }

        var ownedGroup = new ChatThread
        {
            Name = "Owned SQLite Group",
            IsDirectMessage = false,
            OwnerUserId = users[10].Id, // Joined last, must still sort first as owner!
            CreateTime = baseTime
        };
        var ownerlessGroup = new ChatThread
        {
            Name = "Ownerless SQLite Group",
            IsDirectMessage = false,
            OwnerUserId = null,
            CreateTime = baseTime
        };
        db.ChatThreads.AddRange(ownedGroup, ownerlessGroup);
        await db.SaveChangesAsync();

        for (var i = 0; i < users.Count; i++)
        {
            db.UserThreadRelations.Add(new UserThreadRelation
            {
                ThreadId = ownedGroup.Id,
                UserId = users[i].Id,
                JoinTime = baseTime.AddSeconds(i)
            });
            db.UserThreadRelations.Add(new UserThreadRelation
            {
                ThreadId = ownerlessGroup.Id,
                UserId = users[i].Id,
                JoinTime = baseTime.AddSeconds(i)
            });
        }
        await db.SaveChangesAsync();

        var groupIds = new[] { ownedGroup.Id, ownerlessGroup.Id };
        var owners = new Dictionary<int, string?>
        {
            [ownedGroup.Id] = ownedGroup.OwnerUserId,
            [ownerlessGroup.Id] = ownerlessGroup.OwnerUserId
        };
        var counts = new Dictionary<int, int>
        {
            [ownedGroup.Id] = users.Count,
            [ownerlessGroup.Id] = users.Count
        };

        var batched = await ThreadReadService.LoadGroupCollageMembersAsync(
            db, groupIds, owners, counts, batchedMemberThreshold: 200);
        var perThread = await ThreadReadService.LoadGroupCollageMembersAsync(
            db, groupIds, owners, counts, batchedMemberThreshold: 5);

        foreach (var gid in groupIds)
        {
            Assert.HasCount(9, batched[gid]);
            Assert.HasCount(9, perThread[gid]);
            CollectionAssert.AreEqual(
                batched[gid].Select(x => x.UserId).ToList(),
                perThread[gid].Select(x => x.UserId).ToList(),
                $"Batched and per-thread SQLite top-9 results differed for thread {gid}.");
        }

        // Owned group: owner (user-10) first despite joining last, followed by user-00..user-07.
        Assert.AreEqual("sqlite-collage-user-10", batched[ownedGroup.Id][0].UserId);
        Assert.AreEqual("sqlite-collage-user-00", batched[ownedGroup.Id][1].UserId);
        Assert.AreEqual("sqlite-collage-user-07", batched[ownedGroup.Id][8].UserId);

        // Ownerless group: earliest 9 joiners (user-00..user-08).
        Assert.AreEqual("sqlite-collage-user-00", batched[ownerlessGroup.Id][0].UserId);
        Assert.AreEqual("sqlite-collage-user-08", batched[ownerlessGroup.Id][8].UserId);
    }
}

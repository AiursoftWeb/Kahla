using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.BackgroundJobs;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaStage10Tests : TestBase
{
    private async Task<(HttpClient Client, string UserId)> CreateUserSessionAsync(string prefix)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler) { BaseAddress = Http.BaseAddress };

        var html = await client.GetStringAsync("/Account/Register");
        var m = Regex.Match(html, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(m.Success, "Missing CSRF token on /Account/Register");

        var userName = $"{prefix}-{Guid.NewGuid():N}"[..20];
        const string password = "Test-Password-123";
        var reg = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = $"{userName}@aiursoft.com",
            ["Password"] = password,
            ["ConfirmPassword"] = password,
            ["__RequestVerificationToken"] = m.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, reg.StatusCode);
        await AcceptCurrentLegalTermsAsync(client);

        var meJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await client.GetStringAsync("/api/session/me"))!;
        return (client, meJson["id"]!.ToString()!);
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response) where T : AiurResponse
    {
        var json = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {json}");
        return JsonConvert.DeserializeObject<T>(json)!;
    }

    private static byte[] MakePng(SKColor color)
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [TestMethod]
    public async Task ExpiredChatAttachmentsAreCleanedAlongWithDerivedCachesWhileRecentAndAvatarsSurvive()
    {
        var (alice, _) = await CreateUserSessionAsync("s10a");
        using (alice)
        {
            var group = await ReadProtocolAsync<ThreadDetailResponse>(
                await alice.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Retention Test Group",
                    AllowDirectJoinWithoutInvitation = true
                }));

            // Upload an avatar and mark it old (200 days ago) — must NEVER expire by age
            var avatarGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
                await alice.PostAsync("/api/storage/avatar/upload-token", null));
            string avatarPath;
            using (var form = new MultipartFormDataContent())
            {
                form.Add(new ByteArrayContent(MakePng(SKColors.RoyalBlue)), "file", "avatar.png");
                var up = await alice.PostAsync(avatarGrant.UploadUrl, form);
                up.EnsureSuccessStatusCode();
                var upJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await up.Content.ReadAsStringAsync())!;
                avatarPath = (upJson["Path"] ?? upJson["path"])!.ToString()!;
            }

            await ReadProtocolAsync<AiurResponse>(
                await alice.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
                {
                    AvatarRelativePath = avatarPath
                }));

            // Prepare a recent chat file (10 days old) and an expired chat file (121 days old) + derived caches
            var oldDate = DateTime.UtcNow.AddDays(-121);
            var recentDate = DateTime.UtcNow.AddDays(-10);
            var oldRel = $"chat/{group.Id}/{oldDate:yyyy/MM/dd}/expired-photo.png";
            var recentRel = $"chat/{group.Id}/{recentDate:yyyy/MM/dd}/recent-photo.png";
            var avatarOldThumbRel = Path.Combine(
                Path.GetDirectoryName(avatarPath) ?? string.Empty,
                $"{Path.GetFileNameWithoutExtension(avatarPath)}_w128_h128{Path.GetExtension(avatarPath)}");

            string oldVault, oldCompressed, oldClearExif, recentVault, avatarPhysical, avatarThumb;
            using (var scope = Server!.Services.CreateScope())
            {
                var folders = scope.ServiceProvider.GetRequiredService<FeatureFoldersProvider>();
                oldVault = Path.Combine(folders.GetVaultFolder(), oldRel);
                oldCompressed = Path.Combine(folders.GetCompressedFolder(), "Vault", $"chat/{group.Id}/{oldDate:yyyy/MM/dd}/expired-photo_w512.png");
                oldClearExif = Path.Combine(folders.GetClearExifFolder(), "Vault", oldRel);
                recentVault = Path.Combine(folders.GetVaultFolder(), recentRel);
                avatarPhysical = Path.Combine(folders.GetWorkspaceFolder(), avatarPath);
                avatarThumb = Path.Combine(folders.GetCompressedFolder(), "Workspace", avatarOldThumbRel);

                foreach (var target in new[] { oldVault, oldCompressed, oldClearExif, recentVault, avatarThumb })
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await File.WriteAllBytesAsync(target, MakePng(SKColors.SeaGreen));
                }

                File.SetLastWriteTimeUtc(oldVault, oldDate);
                File.SetLastWriteTimeUtc(oldCompressed, oldDate);
                File.SetLastWriteTimeUtc(oldClearExif, oldDate);
                Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(oldVault)!, oldDate);
                File.SetLastWriteTimeUtc(recentVault, recentDate);
                File.SetLastWriteTimeUtc(avatarPhysical, DateTime.UtcNow.AddDays(-200));
                File.SetLastWriteTimeUtc(avatarThumb, DateTime.UtcNow.AddDays(-200));

                // 1) Setting retention to 0 disables age-based cleanup
                var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
                await settings.UpdateSettingAsync(SettingsMap.ChatAttachmentRetentionDays, "0");

                var chatJob = ActivatorUtilities.CreateInstance<OrphanChatStorageCleanupJob>(scope.ServiceProvider);
                await chatJob.ExecuteAsync();
                Assert.IsTrue(File.Exists(oldVault), "Retention=0 must keep old chat attachments.");

                // 2) Setting retention to 120 removes old attachment + derived caches, preserves recent & avatar
                await settings.UpdateSettingAsync(SettingsMap.ChatAttachmentRetentionDays, "120");
                await chatJob.ExecuteAsync();

                var avatarJob = ActivatorUtilities.CreateInstance<OrphanAvatarCleanupJob>(scope.ServiceProvider);
                await avatarJob.ExecuteAsync();

                Assert.IsFalse(File.Exists(oldVault), "121-day chat file must be removed.");
                Assert.IsFalse(File.Exists(oldCompressed), "121-day compressed thumbnail must be removed.");
                Assert.IsFalse(File.Exists(oldClearExif), "121-day ClearExif cache must be removed.");
                Assert.IsTrue(File.Exists(recentVault), "10-day chat file must survive.");
                Assert.IsTrue(File.Exists(avatarPhysical), "Active 200-day user avatar must survive.");
                Assert.IsTrue(File.Exists(avatarThumb), "Derived cache for active avatar must survive.");
            }

            // 3) sign-download returns Expired=true (empty Url) for deleted file, valid Url for recent file
            var signResp = await ReadProtocolAsync<SignChatDownloadsResponse>(
                await alice.PostAsJsonAsync($"/api/storage/threads/{group.Id}/sign-download", new SignChatDownloadsRequest
                {
                    Paths = [oldRel, recentRel]
                }));
            var oldSigned = signResp.Items.Single(i => i.Path == oldRel);
            var recentSigned = signResp.Items.Single(i => i.Path == recentRel);
            Assert.IsTrue(oldSigned.Expired);
            Assert.AreEqual(string.Empty, oldSigned.Url);
            Assert.IsFalse(recentSigned.Expired);
            Assert.IsFalse(string.IsNullOrEmpty(recentSigned.Url));
        }
    }

    [TestMethod]
    public async Task ThreadsIndexPaginatesAndDoesNotOpenColdArrayDbPartitions()
    {
        var (owner, _) = await CreateUserSessionAsync("s10p");
        using (owner)
        {
            var group = await ReadProtocolAsync<ThreadDetailResponse>(
                await owner.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Pagination Cold Check"
                }));

            await LoginAsAdmin();
            var page1 = await Http.GetStringAsync("/Threads/Index?page=1");
            Assert.Contains("Pagination Cold Check", page1);

            var details = await Http.GetStringAsync($"/Threads/Details/{group.Id}");
            Assert.Contains("Pagination Cold Check", details);

            using var scope = Server!.Services.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<MessageStorageService>();
            Assert.IsNotNull(storage.TryGetCachedThreadHead(group.Id));
            Assert.AreEqual(0, storage.TryGetCachedThreadHead(group.Id)!.TotalCount);
        }
    }

    [TestMethod]
    public void DissolvingThreadRemovesVaultCompressedAndClearExifCaches()
    {
        using var scope = Server!.Services.CreateScope();
        var folders = scope.ServiceProvider.GetRequiredService<FeatureFoldersProvider>();
        var cleanup = scope.ServiceProvider.GetRequiredService<ChatStorageCleanupService>();
        const int fakeThreadId = 999888;

        var targets = new[]
        {
            Path.Combine(folders.GetVaultFolder(), "chat", fakeThreadId.ToString(), "2026/01/01/a.png"),
            Path.Combine(folders.GetCompressedFolder(), "Vault", "chat", fakeThreadId.ToString(), "2026/01/01/a_w512.png"),
            Path.Combine(folders.GetClearExifFolder(), "Vault", "chat", fakeThreadId.ToString(), "2026/01/01/a.png"),
            Path.Combine(folders.GetWorkspaceFolder(), "thread-icons", fakeThreadId.ToString(), "icon.png"),
            Path.Combine(folders.GetCompressedFolder(), "Workspace", "thread-icons", fakeThreadId.ToString(), "icon_w128_h128.png"),
            Path.Combine(folders.GetClearExifFolder(), "Workspace", "thread-icons", fakeThreadId.ToString(), "icon.png")
        };

        foreach (var file in targets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, [1, 2, 3]);
        }

        cleanup.DeleteThreadStorageDirectories(fakeThreadId);

        foreach (var file in targets)
        {
            Assert.IsFalse(File.Exists(file), $"Expected '{file}' to be deleted when dissolving thread.");
        }
    }

    [TestMethod]
    public async Task GetMyThreadsServesColdPartitionMetadataFromSqlWithoutOpeningArrayDbHandles()
    {
        var (alice, aliceId) = await CreateUserSessionAsync("s10cold");
        using (alice)
        {
            var group = await ReadProtocolAsync<ThreadDetailResponse>(
                await alice.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Cold Meta Guild"
                }));

            var sendResp = await ReadProtocolAsync<SendMessageResponse>(
                await alice.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
                {
                    Commits =
                    [
                        new PushMessageCommitInput { Content = "First message" },
                        new PushMessageCommitInput { Content = "Cold-head final preview" }
                    ]
                }));
            Assert.AreEqual(Code.JobDone, sendResp.Code);
            Assert.AreEqual(2, sendResp.TotalCount);

            var headBuffer = GetService<ThreadHeadWriteBehindService>();
            await headBuffer.FlushAsync();

            ChatThread persistedThread;
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                persistedThread = await db.ChatThreads.AsNoTracking().SingleAsync(t => t.Id == group.Id);
                Assert.AreEqual(2, persistedThread.TotalMessageCount);
                Assert.AreEqual("Cold-head final preview", persistedThread.LastMessagePreview);
                Assert.IsNotNull(persistedThread.LastMessageTime);
                Assert.AreEqual(aliceId, persistedThread.LastMessageSenderId);
            }

            // Fresh MessageStorageService on same folder has 0 open partitions and empty _headCache.
            var storageRoot = Path.GetDirectoryName(GetService<MessageStorageService>().StorageDirectory)!;
            var freshConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = storageRoot })
                .Build();
            await using var freshStorage = new MessageStorageService(
                new StorageRootPathProvider(freshConfig),
                freshConfig,
                NullLogger<MessageStorageService>.Instance);
            Assert.AreEqual(0, freshStorage.OpenPartitionsCount);

            // Overlay cleared + freshStorage cold -> ResolveThreadHead must serve SQL metadata with 0 handles opened.
            headBuffer.ClearForThread(group.Id);
            var resolved = headBuffer.ResolveThreadHead(persistedThread, freshStorage);
            Assert.AreEqual(0, freshStorage.OpenPartitionsCount, "SQL-backed ResolveThreadHead must not open cold ArrayDb partitions.");
            Assert.AreEqual(2, resolved.TotalCount);
            Assert.IsNotNull(resolved.LastMessage);
            Assert.AreEqual("Cold-head final preview", resolved.LastMessage.Preview);
            Assert.AreEqual(aliceId, resolved.LastMessage.SenderId);

            // GET /api/threads also stays consistent with evicted host head cache.
            GetService<MessageStorageService>().EvictHeadCacheEntry(group.Id);
            var mine = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(await alice.GetAsync("/api/threads"));
            Assert.IsNotNull(mine.Items);
            var summary = mine.Items.Single(t => t.Id == group.Id);
            Assert.AreEqual(2, summary.TotalMessageCount);
            Assert.AreEqual("Cold-head final preview", summary.LastMessagePreview);
            Assert.AreEqual(aliceId, summary.LastMessageSenderId);

            // Legacy pre-migration thread (empty SQL metadata, existing .dat file) triggers one-time lazy backfill.
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                var entity = await db.ChatThreads.SingleAsync(t => t.Id == group.Id);
                entity.TotalMessageCount = 0;
                entity.LastMessagePreview = null;
                entity.LastMessageTime = null;
                entity.LastMessageSenderId = null;
                await db.SaveChangesAsync();
                persistedThread = entity;
            }

            var backfilled = headBuffer.ResolveThreadHead(persistedThread, freshStorage);
            Assert.AreEqual(2, backfilled.TotalCount);
            Assert.AreEqual(1, freshStorage.OpenPartitionsCount, "Legacy backfill should open the cold partition once.");
            await headBuffer.FlushAsync();

            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                var after = await db.ChatThreads.AsNoTracking().SingleAsync(t => t.Id == group.Id);
                Assert.AreEqual(2, after.TotalMessageCount);
                Assert.AreEqual("Cold-head final preview", after.LastMessagePreview);
                Assert.AreEqual(aliceId, after.LastMessageSenderId);
            }
        }
    }

    [TestMethod]
    public async Task StreamingCleanupSkipsRecentDateFoldersAndCleansUserScopedOrphanAvatarsAndIcons()
    {
        var (alice, aliceId) = await CreateUserSessionAsync("s10stream");
        using (alice)
        {
            var group = await ReadProtocolAsync<ThreadDetailResponse>(
                await alice.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Icon Stream Guild" }));

            var oldUtc = DateTime.UtcNow.AddDays(-2);
            var recentUtc = DateTime.UtcNow.AddDays(-1);
            string oldUserAvatar, currentUserAvatar, oldThreadIcon, activeThreadIcon, recentVaultFile;

            using (var scope = Server!.Services.CreateScope())
            {
                var folders = scope.ServiceProvider.GetRequiredService<FeatureFoldersProvider>();
                var workspace = folders.GetWorkspaceFolder();
                var vault = folders.GetVaultFolder();

                var oldAvatarRel = $"avatar/{aliceId}/old-stream.png";
                var currentAvatarRel = $"avatar/{aliceId}/current-stream.png";
                oldUserAvatar = Path.Combine(workspace, oldAvatarRel);
                currentUserAvatar = Path.Combine(workspace, currentAvatarRel);
                Directory.CreateDirectory(Path.GetDirectoryName(oldUserAvatar)!);
                await File.WriteAllBytesAsync(oldUserAvatar, MakePng(SKColors.Gray));
                await File.WriteAllBytesAsync(currentUserAvatar, MakePng(SKColors.Blue));
                File.SetLastWriteTimeUtc(oldUserAvatar, oldUtc);
                File.SetLastWriteTimeUtc(currentUserAvatar, oldUtc);

                var oldIconRel = $"thread-icons/{group.Id}/old-icon.png";
                var activeIconRel = $"thread-icons/{group.Id}/active-icon.png";
                oldThreadIcon = Path.Combine(workspace, oldIconRel);
                activeThreadIcon = Path.Combine(workspace, activeIconRel);
                Directory.CreateDirectory(Path.GetDirectoryName(oldThreadIcon)!);
                await File.WriteAllBytesAsync(oldThreadIcon, MakePng(SKColors.Orange));
                await File.WriteAllBytesAsync(activeThreadIcon, MakePng(SKColors.Green));
                File.SetLastWriteTimeUtc(oldThreadIcon, oldUtc);
                File.SetLastWriteTimeUtc(activeThreadIcon, oldUtc);

                var recentRel = $"chat/{group.Id}/{recentUtc:yyyy/MM/dd}/keep.png";
                recentVaultFile = Path.Combine(vault, recentRel);
                Directory.CreateDirectory(Path.GetDirectoryName(recentVaultFile)!);
                await File.WriteAllBytesAsync(recentVaultFile, MakePng(SKColors.Purple));
                File.SetLastWriteTimeUtc(recentVaultFile, recentUtc);

                var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                var user = await db.Users.SingleAsync(u => u.Id == aliceId);
                user.AvatarRelativePath = currentAvatarRel;
                var thread = await db.ChatThreads.SingleAsync(t => t.Id == group.Id);
                thread.IconFilePath = activeIconRel;
                await db.SaveChangesAsync();

                var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
                await settings.UpdateSettingAsync(SettingsMap.ChatAttachmentRetentionDays, "120");

                var avatarJob = ActivatorUtilities.CreateInstance<OrphanAvatarCleanupJob>(scope.ServiceProvider);
                await avatarJob.ExecuteAsync();
                var chatJob = ActivatorUtilities.CreateInstance<OrphanChatStorageCleanupJob>(scope.ServiceProvider);
                await chatJob.ExecuteAsync();
            }

            Assert.IsFalse(File.Exists(oldUserAvatar), "Old unreferenced user-scoped avatar must be removed.");
            Assert.IsTrue(File.Exists(currentUserAvatar), "Active user-scoped avatar must be preserved.");
            Assert.IsFalse(File.Exists(oldThreadIcon), "Old unreferenced thread icon must be removed.");
            Assert.IsTrue(File.Exists(activeThreadIcon), "Active thread icon must be preserved.");
            Assert.IsTrue(File.Exists(recentVaultFile), "Recent chat attachment inside skipped date folder must survive.");
        }
    }
}

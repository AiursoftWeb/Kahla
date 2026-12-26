using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.BackgroundJobs;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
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
}

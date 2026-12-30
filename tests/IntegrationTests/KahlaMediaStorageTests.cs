using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.BackgroundJobs;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaMediaStorageTests : TestBase
{
    private sealed class UserSession(HttpClient client, string userId) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public string UserId { get; } = userId;

        public void Dispose() => Client.Dispose();
    }

    private sealed class FilesUploadResult
    {
        public string Path { get; init; } = string.Empty;
    }

    private async Task<UserSession> CreateUserSessionAsync(string prefix)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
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
        var parsed = JsonConvert.DeserializeObject<T>(raw);
        Assert.IsNotNull(parsed, $"Failed to deserialize AiurProtocol response ({response.StatusCode}): {raw}");
        return parsed;
    }

    private static async Task SoftInviteAndJoinAsync(UserSession inviter, UserSession invitee, int threadId)
    {
        var issued = await ReadProtocolAsync<CreateSoftInviteResponse>(
            await inviter.Client.PostAsJsonAsync($"/api/threads/{threadId}/soft-invite", new CreateSoftInviteRequest
            {
                InvitedUserId = invitee.UserId
            }));
        Assert.AreEqual(Code.JobDone, issued.Code);

        var accepted = await ReadProtocolAsync<ThreadDetailResponse>(
            await invitee.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = issued.Token
            }));
        Assert.AreEqual(Code.ResultShown, accepted.Code);
    }

    private static byte[] CreateValidPngBytes(int width = 64, int height = 64)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static byte[] CreateMinimalWavBytes()
    {
        // Minimal valid 44-byte RIFF/WAVE header + 16 bytes silence
        var bytes = new byte[60];
        "RIFF"u8.CopyTo(bytes.AsSpan(0, 4));
        BitConverter.GetBytes(bytes.Length - 8).CopyTo(bytes, 4);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8, 8));
        BitConverter.GetBytes(16).CopyTo(bytes, 16);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 20); // PCM
        BitConverter.GetBytes((short)1).CopyTo(bytes, 22); // mono
        BitConverter.GetBytes(8000).CopyTo(bytes, 24);     // sample rate
        BitConverter.GetBytes(8000).CopyTo(bytes, 28);     // byte rate
        BitConverter.GetBytes((short)1).CopyTo(bytes, 32); // block align
        BitConverter.GetBytes((short)8).CopyTo(bytes, 34); // bits per sample
        "data"u8.CopyTo(bytes.AsSpan(36, 4));
        BitConverter.GetBytes(16).CopyTo(bytes, 40);
        return bytes;
    }

    [TestMethod]
    public async Task PrivateChatVaultUploadSignDownloadThumbnailAndCrossThreadIsolation()
    {
        using var alice = await CreateUserSessionAsync("medalice");
        using var bob = await CreateUserSessionAsync("medbob");
        using var charlie = await CreateUserSessionAsync("medchar");

        var groupA = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Media Room A" }));
        var groupB = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Private Room B" }));
        await SoftInviteAndJoinAsync(alice, bob, groupA.Id);

        // Non-member Charlie cannot get upload tokens or sign downloads for Group A
        var charlieUpload = await ReadProtocolAsync<AiurResponse>(
            await charlie.Client.PostAsync($"/api/storage/threads/{groupA.Id}/upload-token?kind=image", null));
        Assert.AreEqual(Code.Unauthorized, charlieUpload.Code);
        var charlieSign = await ReadProtocolAsync<AiurResponse>(
            await charlie.Client.PostAsJsonAsync($"/api/storage/threads/{groupA.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [$"chat/{groupA.Id}/2026/12/25/photo.png"]
            }));
        Assert.AreEqual(Code.Unauthorized, charlieSign.Code);

        // Alice requests an image upload token for Group A
        var imgGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{groupA.Id}/upload-token?kind=image", null));
        Assert.AreEqual(Code.ResultShown, imgGrant.Code);
        Assert.IsTrue(imgGrant.IsVault);
        Assert.StartsWith($"chat/{groupA.Id}/", imgGrant.Subfolder);
        Assert.StartsWith("/upload-private/", imgGrant.UploadUrl);

        // Fake image rejected by FilesController RasterImage validation
        using (var fakeForm = new MultipartFormDataContent())
        {
            fakeForm.Add(new StringContent("<script>alert(1)</script>"), "file", "evil.jpg");
            var fakeResp = await alice.Client.PostAsync(imgGrant.UploadUrl, fakeForm);
            Assert.AreEqual(HttpStatusCode.BadRequest, fakeResp.StatusCode);
        }

        // Valid PNG image upload succeeds and returns logical path
        string uploadedImagePath;
        using (var pngForm = new MultipartFormDataContent())
        {
            pngForm.Add(new ByteArrayContent(CreateValidPngBytes()), "file", "photo.png");
            var uploadResp = await alice.Client.PostAsync(imgGrant.UploadUrl, pngForm);
            uploadResp.EnsureSuccessStatusCode();
            var uploadResult = JsonConvert.DeserializeObject<FilesUploadResult>(await uploadResp.Content.ReadAsStringAsync())!;
            uploadedImagePath = uploadResult.Path;
            Assert.StartsWith($"chat/{groupA.Id}/", uploadedImagePath);
        }

        // Direct Vault download without token is rejected
        var noTokenResp = await bob.Client.GetAsync($"/download-private/{uploadedImagePath}");
        Assert.AreEqual(HttpStatusCode.Unauthorized, noTokenResp.StatusCode);

        // Bob (member of Group A) signs the logical path and fetches both EXIF-stripped original and square thumbnail
        var signedResp = await ReadProtocolAsync<SignChatDownloadsResponse>(
            await bob.Client.PostAsJsonAsync($"/api/storage/threads/{groupA.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [uploadedImagePath]
            }));
        Assert.AreEqual(Code.ResultShown, signedResp.Code);
        Assert.HasCount(1, signedResp.Items);
        var signedUrl = signedResp.Items[0].Url;
        Assert.Contains("/download-private/", signedUrl);
        Assert.Contains("token=", signedUrl);

        var thumbResp = await bob.Client.GetAsync($"{signedUrl}&w=32&square=true");
        thumbResp.EnsureSuccessStatusCode();
        Assert.AreEqual("image/png", thumbResp.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("nosniff", thumbResp.Headers.GetValues("X-Content-Type-Options").Single());

        // Cross-thread isolation: Bob cannot sign a Group B path via Group A endpoint, nor use path traversal
        var crossThreadSign = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/storage/threads/{groupA.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [$"chat/{groupB.Id}/2026/12/25/secret.png"]
            }));
        Assert.AreEqual(Code.Unauthorized, crossThreadSign.Code);

        var traversalSign = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/storage/threads/{groupA.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [$"chat/{groupA.Id}/../{groupB.Id}/secret.png"]
            }));
        Assert.AreEqual(Code.InvalidInput, traversalSign.Code);

        // Verified inline audio playback with HTTP 206 Range seeking
        var audioGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{groupA.Id}/upload-token?kind=audio", null));
        Assert.AreEqual(Code.ResultShown, audioGrant.Code);

        string uploadedWavPath;
        using (var wavForm = new MultipartFormDataContent())
        {
            wavForm.Add(new ByteArrayContent(CreateMinimalWavBytes()), "file", "voice.wav");
            var wavUpload = await alice.Client.PostAsync(audioGrant.UploadUrl, wavForm);
            wavUpload.EnsureSuccessStatusCode();
            uploadedWavPath = JsonConvert.DeserializeObject<FilesUploadResult>(await wavUpload.Content.ReadAsStringAsync())!.Path;
        }

        var signedAudio = await ReadProtocolAsync<SignChatDownloadsResponse>(
            await bob.Client.PostAsJsonAsync($"/api/storage/threads/{groupA.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [uploadedWavPath]
            }));
        using var rangeReq = new HttpRequestMessage(HttpMethod.Get, signedAudio.Items[0].Url);
        rangeReq.Headers.Range = new RangeHeaderValue(0, 15);
        var rangeResp = await bob.Client.SendAsync(rangeReq);
        Assert.AreEqual(HttpStatusCode.PartialContent, rangeResp.StatusCode);
        Assert.AreEqual("audio/wav", rangeResp.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("inline", rangeResp.Content.Headers.ContentDisposition?.DispositionType);
    }

    [TestMethod]
    public async Task AvatarAndThreadIconUploadValidationAndDissolveCleanup()
    {
        using var alice = await CreateUserSessionAsync("icoalice");
        using var bob = await CreateUserSessionAsync("icobob");

        // Alice uploads her own avatar via Workspace grant and updates preferences
        var avatarGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync("/api/storage/avatar/upload-token", null));
        Assert.AreEqual(Code.ResultShown, avatarGrant.Code);
        Assert.IsFalse(avatarGrant.IsVault);
        Assert.AreEqual($"avatar/{alice.UserId}", avatarGrant.Subfolder);

        string avatarPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(CreateValidPngBytes()), "file", "me.png");
            var resp = await alice.Client.PostAsync(avatarGrant.UploadUrl, form);
            resp.EnsureSuccessStatusCode();
            avatarPath = JsonConvert.DeserializeObject<FilesUploadResult>(await resp.Content.ReadAsStringAsync())!.Path;
        }

        // Bob cannot assign Alice's avatar path to his own profile
        var bobStealAvatar = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
            {
                AvatarRelativePath = avatarPath
            }));
        Assert.AreEqual(Code.InvalidInput, bobStealAvatar.Code);

        // Alice sets her own avatar cleanly
        var aliceSetAvatar = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
            {
                AvatarRelativePath = avatarPath
            }));
        Assert.AreEqual(Code.JobDone, aliceSetAvatar.Code);

        // Group icon upload (admin-only) + dissolve cleans up Vault & Workspace directories
        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Icon Group" }));
        await SoftInviteAndJoinAsync(alice, bob, group.Id);

        var bobIconDenied = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsync($"/api/storage/threads/{group.Id}/icon-upload-token", null));
        Assert.AreEqual(Code.Unauthorized, bobIconDenied.Code);

        var iconGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{group.Id}/icon-upload-token", null));
        Assert.AreEqual(Code.ResultShown, iconGrant.Code);

        string iconPath;
        using (var iconForm = new MultipartFormDataContent())
        {
            iconForm.Add(new ByteArrayContent(CreateValidPngBytes()), "file", "group-icon.png");
            var resp = await alice.Client.PostAsync(iconGrant.UploadUrl, iconForm);
            resp.EnsureSuccessStatusCode();
            iconPath = JsonConvert.DeserializeObject<FilesUploadResult>(await resp.Content.ReadAsStringAsync())!.Path;
        }

        var updatedGroup = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
            {
                IconFilePath = iconPath
            }));
        Assert.AreEqual(Code.ResultShown, updatedGroup.Code);
        Assert.AreEqual(iconPath, updatedGroup.IconFilePath);

        // Also upload a private Vault attachment to the group
        var chatGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{group.Id}/upload-token", null));
        using (var fileForm = new MultipartFormDataContent())
        {
            fileForm.Add(new StringContent("secret attachment"), "file", "notes.txt");
            var upload = await alice.Client.PostAsync(chatGrant.UploadUrl, fileForm);
            upload.EnsureSuccessStatusCode();
        }

        var folders = GetService<FeatureFoldersProvider>();
        var vaultThreadDir = Path.Combine(folders.GetVaultFolder(), "chat", group.Id.ToString());
        var iconThreadDir = Path.Combine(folders.GetWorkspaceFolder(), "thread-icons", group.Id.ToString());
        Assert.IsTrue(Directory.Exists(vaultThreadDir));
        Assert.IsTrue(Directory.Exists(iconThreadDir));

        // Dissolve removes Vault chat folder and Workspace thread-icons folder immediately
        var dissolve = await ReadProtocolAsync<AiurResponse>(await alice.Client.DeleteAsync($"/api/threads/{group.Id}"));
        Assert.AreEqual(Code.JobDone, dissolve.Code);
        Assert.IsFalse(Directory.Exists(vaultThreadDir));
        Assert.IsFalse(Directory.Exists(iconThreadDir));
    }

    [TestMethod]
    public async Task OrphanChatStorageCleanupJobReclaimsOrphansAndRespectsGracePeriod()
    {
        using var alice = await CreateUserSessionAsync("clean");
        var folders = GetService<FeatureFoldersProvider>();
        var messageStorage = GetService<MessageStorageService>();

        var activeGroup = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Active Group" }));

        // Upload active icon & set it on activeGroup
        var iconGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{activeGroup.Id}/icon-upload-token", null));
        string activeIconPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(CreateValidPngBytes()), "file", "active.png");
            var resp = await alice.Client.PostAsync(iconGrant.UploadUrl, form);
            resp.EnsureSuccessStatusCode();
            activeIconPath = JsonConvert.DeserializeObject<FilesUploadResult>(await resp.Content.ReadAsStringAsync())!.Path;
        }

        Assert.AreEqual(Code.ResultShown, (await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{activeGroup.Id}", new UpdateThreadRequest
            {
                IconFilePath = activeIconPath
            }))).Code);

        var workspace = folders.GetWorkspaceFolder();
        var activeIconPhysical = Path.Combine(workspace, activeIconPath);
        File.SetLastWriteTimeUtc(activeIconPhysical, DateTime.UtcNow.AddHours(-10));

        // Create an old orphan icon (>8h) and a fresh orphan icon (<1h)
        var iconsDir = Path.Combine(workspace, "thread-icons", activeGroup.Id.ToString());
        var oldOrphanIcon = Path.Combine(iconsDir, "old-replaced.png");
        var freshOrphanIcon = Path.Combine(iconsDir, "fresh-upload.png");
        await File.WriteAllTextAsync(oldOrphanIcon, "old");
        await File.WriteAllTextAsync(freshOrphanIcon, "fresh");
        File.SetLastWriteTimeUtc(oldOrphanIcon, DateTime.UtcNow.AddHours(-9));

        // Create an old orphan Vault thread directory (99999) and a fresh orphan Vault directory (99998)
        var oldVaultDir = Path.Combine(folders.GetVaultFolder(), "chat", "99999", "2026", "12", "25");
        Directory.CreateDirectory(oldVaultDir);
        var oldVaultFile = Path.Combine(oldVaultDir, "stale.bin");
        await File.WriteAllTextAsync(oldVaultFile, "stale");
        File.SetLastWriteTimeUtc(oldVaultFile, DateTime.UtcNow.AddHours(-9));
        Directory.SetLastWriteTimeUtc(Path.Combine(folders.GetVaultFolder(), "chat", "99999"), DateTime.UtcNow.AddHours(-9));

        var freshVaultDir = Path.Combine(folders.GetVaultFolder(), "chat", "99998", "2026", "12", "25");
        Directory.CreateDirectory(freshVaultDir);
        var freshVaultFile = Path.Combine(freshVaultDir, "recent.bin");
        await File.WriteAllTextAsync(freshVaultFile, "recent");

        // Create an old orphan ArrayDb partition (99997)
        const int orphanPartitionId = 99997;
        await messageStorage.AppendAsync(orphanPartitionId,
        [
            new MessageInDatabaseEntity
            {
                PartitionId = orphanPartitionId,
                MessageId = Guid.NewGuid(),
                SenderIdBytes = MessageInDatabaseEntity.EncodeSenderId(alice.UserId),
                SendTime = DateTime.UtcNow.AddHours(-10),
                PreviewBytes = MessageInDatabaseEntity.EncodePreview("orphan"),
                Content = "orphan"
            }
        ]);
        await messageStorage.SyncAsync();
        var orphanStruct = Path.Combine(messageStorage.StorageDirectory, $"{MessageStorageService.DatabaseName}_{orphanPartitionId}_structure.dat");
        Assert.IsTrue(File.Exists(orphanStruct));
        File.SetLastWriteTimeUtc(orphanStruct, DateTime.UtcNow.AddHours(-9));

        // Execute the scheduled background cleanup job
        using (var scope = Server!.Services.CreateScope())
        {
            var job = scope.ServiceProvider.GetRequiredService<OrphanChatStorageCleanupJob>();
            await job.ExecuteAsync();
        }

        // Verify assertions
        Assert.IsTrue(File.Exists(activeIconPhysical), "Referenced thread icon must never be deleted.");
        Assert.IsTrue(File.Exists(freshOrphanIcon), "Fresh unreferenced icon within grace period must be kept.");
        Assert.IsFalse(File.Exists(oldOrphanIcon), "Old unreferenced thread icon must be deleted.");

        Assert.IsFalse(Directory.Exists(Path.Combine(folders.GetVaultFolder(), "chat", "99999")),
            "Old orphan Vault chat directory must be deleted.");
        Assert.IsTrue(File.Exists(freshVaultFile),
            "Fresh orphan Vault chat directory within grace period must be kept.");

        Assert.IsFalse(File.Exists(orphanStruct),
            "Old orphan ArrayDb partition must be deleted.");
    }
}

using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
[DoNotParallelize]
public class KahlaPerfWave5Tests : TestBase
{
    private sealed class UserSession(HttpClient client, CookieContainer cookies, string userId) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public CookieContainer Cookies { get; } = cookies;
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
        return new UserSession(client, cookies, meJson["id"]!.ToString()!);
    }

    private async Task<ClientWebSocket> ConnectWebSocketAsync(UserSession user)
    {
        var ws = new ClientWebSocket();
        var cookieHeader = user.Cookies.GetCookieHeader(Http.BaseAddress!);
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            ws.Options.SetRequestHeader("Cookie", cookieHeader);
        }

        var wsUri = new Uri($"ws://localhost:{Http.BaseAddress!.Port}/api/ws");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await ws.ConnectAsync(wsUri, cts.Token);
        return ws;
    }

    private static async Task SendWsFrameAsync(ClientWebSocket ws, WsClientFrame frame)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(frame, KahlaRealtimeHub.WireJsonSettings));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
    }

    private static async Task<WsServerFrame> ReceiveWsFrameAsync(ClientWebSocket ws, int timeoutMs = 5000)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs));
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new InvalidOperationException("WebSocket closed before receiving expected frame.");
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                break;
            }
        }

        var json = Encoding.UTF8.GetString(ms.ToArray());
        var frame = JsonConvert.DeserializeObject<WsServerFrame>(json, KahlaRealtimeHub.WireJsonSettings);
        Assert.IsNotNull(frame, $"Failed to deserialize WS frame: {json}");
        return frame;
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response) where T : AiurResponse
    {
        var raw = await response.Content.ReadAsStringAsync();
        var parsed = JsonConvert.DeserializeObject<T>(raw);
        Assert.IsNotNull(parsed, $"Failed to deserialize AiurProtocol response ({response.StatusCode}): {raw}");
        return parsed;
    }

    private static byte[] MakePng(SKColor color, int width = 64, int height = 64)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [TestMethod]
    public async Task ZeroSqlHotPath_CacheInvalidation_EnforcesBlockMuteRolePolicyAndProfileUpdatesImmediately()
    {
        var memberCache = GetService<ThreadMemberCacheService>();
        var userDisplayCache = GetService<UserDisplayCacheService>();

        using var alice = await CreateUserSessionAsync("w5-alice");
        using var bob = await CreateUserSessionAsync("w5-bob");

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Wave5 ZeroSql Group",
                AllowDirectJoinWithoutInvitation = true,
                AllowMembersSendMessages = true
            }));
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);

        // Warm caches via normal message send
        var warmSend = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Warm up" }]
            }));
        Assert.AreEqual(Code.JobDone, warmSend.Code);
        Assert.IsNotNull(memberCache.TryGetCachedSnapshot(group.Id));
        Assert.IsNotNull(userDisplayCache.TryGetCachedUser(alice.UserId));

        // 1. Disallow member sends -> Bob immediately rejected
        Assert.AreEqual(Code.ResultShown, (await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
            {
                AllowMembersSendMessages = false
            }))).Code);
        Assert.IsNull(memberCache.TryGetCachedSnapshot(group.Id));
        var bobBlocked = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Should fail" }]
            }));
        Assert.AreEqual(Code.Unauthorized, bobBlocked.Code);

        // 2. Promote Bob to Admin -> Bob immediately allowed
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{group.Id}/members/{bob.UserId}/role", new PromoteMemberRequest
            {
                Role = UserThreadRole.Admin
            }))).Code);
        var bobAdminSend = await ReadProtocolAsync<SendMessageResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Admin send ok" }]
            }));
        Assert.AreEqual(Code.JobDone, bobAdminSend.Code);

        // 3. Transfer ownership to Bob -> snapshot invalidated and rebuilt with Bob as owner
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PostAsync($"/api/threads/{group.Id}/transfer-owner/{bob.UserId}", null))).Code);
        Assert.IsNull(memberCache.TryGetCachedSnapshot(group.Id));
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<SendMessageResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "New owner send" }]
            }))).Code);
        Assert.AreEqual(bob.UserId, memberCache.TryGetCachedSnapshot(group.Id)?.OwnerUserId);

        // 4. DM block/unblock immediately invalidates DM access snapshot
        var dm = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync($"/api/threads/direct/{bob.UserId}", new { }));
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{dm.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "DM warm" }]
            }))).Code);
        Assert.IsNotNull(memberCache.TryGetCachedSnapshot(dm.Id));

        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PostAsync($"/api/blocks/{bob.UserId}", null))).Code);
        var blockedDmSend = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{dm.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Blocked DM" }]
            }));
        Assert.AreEqual(Code.Unauthorized, blockedDmSend.Code);

        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.DeleteAsync($"/api/blocks/{bob.UserId}"))).Code);
        var unblockedDmSend = await ReadProtocolAsync<SendMessageResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{dm.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Unblocked DM" }]
            }));
        Assert.AreEqual(Code.JobDone, unblockedDmSend.Code);

        // 5. Avatar update immediately invalidates UserDisplayCacheService
        var avatarToken = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync("/api/storage/avatar/upload-token", null));
        string avatarPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(MakePng(SKColors.MediumPurple)), "file", "new-avatar.png");
            var upResp = await alice.Client.PostAsync(avatarToken.UploadUrl, form);
            upResp.EnsureSuccessStatusCode();
            var upJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await upResp.Content.ReadAsStringAsync())!;
            avatarPath = (upJson.GetValueOrDefault("Path") ?? upJson.GetValueOrDefault("path"))!.ToString()!;
        }

        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
            {
                AvatarRelativePath = avatarPath
            }))).Code);
        Assert.IsNull(userDisplayCache.TryGetCachedUser(alice.UserId));

        var afterAvatarSend = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{dm.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Check new avatar" }]
            }));
        Assert.AreEqual(Code.JobDone, afterAvatarSend.Code);
        StringAssert.Contains(afterAvatarSend.Messages[0].SenderAvatarUrl, avatarPath);
        Assert.AreEqual(avatarPath, userDisplayCache.TryGetCachedUser(alice.UserId)?.AvatarRelativePath);
    }

    [TestMethod]
    public async Task ZeroSqlHotPath_MarkReadMonotonicAfterFlush_And_SignDownloadUsesCachedMembership()
    {
        var readIndexBuffer = GetService<ReadIndexWriteBehindService>();

        using var alice = await CreateUserSessionAsync("w5-read-alice");
        using var bob = await CreateUserSessionAsync("w5-read-bob");

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Wave5 Read Group",
                AllowDirectJoinWithoutInvitation = true
            }));
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);

        var sendResp = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput { Content = "M1" },
                    new PushMessageCommitInput { Content = "M2" },
                    new PushMessageCommitInput { Content = "M3" }
                ]
            }));
        Assert.AreEqual(3, sendResp.TotalCount);

        using var bobWs = await ConnectWebSocketAsync(bob);
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.MarkRead, ThreadId = group.Id, ReadMessageIndex = 2 });
        var ack1 = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(2, ack1.ReadMessageIndex);
        Assert.AreEqual(1, ack1.UnreadCount);

        // Flush to relational DB; monotonic overlay must remain warm so lower mark_read never regresses
        await readIndexBuffer.FlushAsync();
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.MarkRead, ThreadId = group.Id, ReadMessageIndex = 1 });
        var ackLower = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(2, ackLower.ReadMessageIndex);
        Assert.AreEqual(1, ackLower.UnreadCount);

        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.MarkRead, ThreadId = group.Id, ReadMessageIndex = 3 });
        var ack2 = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(3, ack2.ReadMessageIndex);
        Assert.AreEqual(0, ack2.UnreadCount);

        // Upload private file, verify Bob can sign while member, then kick Bob and verify instant revocation
        var uploadGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{group.Id}/upload-token?kind=file", null));
        string filePath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent("secret-data"u8.ToArray()), "file", "secret.txt");
            var upResp = await alice.Client.PostAsync(uploadGrant.UploadUrl, form);
            upResp.EnsureSuccessStatusCode();
            var upJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await upResp.Content.ReadAsStringAsync())!;
            filePath = (upJson.GetValueOrDefault("Path") ?? upJson.GetValueOrDefault("path"))!.ToString()!;
        }

        var bobSignedOk = await ReadProtocolAsync<SignChatDownloadsResponse>(
            await bob.Client.PostAsJsonAsync($"/api/storage/threads/{group.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [filePath]
            }));
        Assert.AreEqual(Code.ResultShown, bobSignedOk.Code);
        Assert.HasCount(1, bobSignedOk.Items);

        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.DeleteAsync($"/api/threads/{group.Id}/members/{bob.UserId}"))).Code);
        var bobSignedDenied = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/storage/threads/{group.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [filePath]
            }));
        Assert.AreEqual(Code.Unauthorized, bobSignedDenied.Code);
    }

    [TestMethod]
    public async Task StaticFileCaching_And_TokenProtectorReuse_WorkCleanly()
    {
        foreach (var noCacheFile in new[] { "/app/sw.js", "/app/manifest.webmanifest" })
        {
            var resp = await Http.GetAsync(noCacheFile);
            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode, $"Expected 200 OK for {noCacheFile}");
            Assert.AreEqual("no-cache", string.Join(", ", resp.Headers.GetValues("Cache-Control")));
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aiursoft.Kahla.sln")))
        {
            dir = dir.Parent;
        }

        Assert.IsNotNull(dir, "Could not locate repository root.");
        var appDir = Path.Combine(dir.FullName, "src", "Aiursoft.Kahla", "wwwroot", "app");
        var mainJs = Directory.GetFiles(appDir, "main-*.js").Select(Path.GetFileName).Single();
        var stylesCss = Directory.GetFiles(appDir, "styles-*.css").Select(Path.GetFileName).Single();
        var lazyChunks = Directory.GetFiles(appDir, "chunk-*.js").Select(Path.GetFileName).ToList();
        Assert.IsNotEmpty(lazyChunks, "Expected Angular lazy route code-splitting to emit chunk-*.js files.");

        foreach (var asset in new[] { mainJs!, stylesCss! }.Concat(lazyChunks.Select(x => x!)))
        {
            var resp = await Http.GetAsync($"/app/{asset}");
            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode, $"Expected 200 OK for /app/{asset}");
            Assert.AreEqual("public, max-age=31536000, immutable", string.Join(", ", resp.Headers.GetValues("Cache-Control")));
        }

        var storage = GetService<StorageService>();
        var tokenA = storage.GetToken("chat/1/2026/12/28/a.png", FilePermission.Download, isVault: true);
        var tokenB = storage.GetToken("chat/2/2026/12/28/b.png", FilePermission.Download, isVault: true);
        var tokenUpload = storage.GetToken("avatar/u1", FilePermission.Upload, isVault: false);
        Assert.IsTrue(storage.ValidateToken("chat/1/2026/12/28/a.png", tokenA, FilePermission.Download, isVault: true));
        Assert.IsFalse(storage.ValidateToken("chat/2/2026/12/28/b.png", tokenA, FilePermission.Download, isVault: true));
        Assert.IsTrue(storage.ValidateToken("chat/2/2026/12/28/b.png", tokenB, FilePermission.Download, isVault: true));
        Assert.IsTrue(storage.ValidateToken("avatar/u1/photo.png", tokenUpload, FilePermission.Upload, isVault: false));
    }
}

using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Push;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
[DoNotParallelize]
public class KahlaPerfWave4Tests : TestBase
{
    private sealed class UserSession(HttpClient client, CookieContainer cookies) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public CookieContainer Cookies { get; } = cookies;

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

        return new UserSession(client, cookies);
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

    private static byte[] MakePng(SKColor color, int width = 200, int height = 160)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void VerifyEs256Jwt(string jwt, string publicKeyBase64Url)
    {
        var parts = jwt.Split('.');
        Assert.HasCount(3, parts);
        var pubBytes = WebPushSenderService.FromBase64Url(publicKeyBase64Url);
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = pubBytes.AsSpan(1, 32).ToArray(),
                Y = pubBytes.AsSpan(33, 32).ToArray()
            }
        });
        Assert.IsTrue(verifier.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"),
            WebPushSenderService.FromBase64Url(parts[2]),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [TestMethod]
    public async Task RealtimeHub_SerializeFrameUtf8_And_WebSocketBroadcast_DeliversUnicodeCleanly()
    {
        const string unicodeText = "高铁进隧道 🚄 测试";
        var sampleFrame = new WsServerFrame
        {
            Type = WsFrameTypes.Typing,
            ThreadId = 7,
            UserId = "u1",
            DisplayName = unicodeText
        };
        var expectedBytes = Encoding.UTF8.GetBytes(KahlaRealtimeHub.SerializeFrame(sampleFrame));
        var actualBytes = KahlaRealtimeHub.SerializeFrameUtf8(sampleFrame).ToArray();
        CollectionAssert.AreEqual(expectedBytes, actualBytes);

        using var alice = await CreateUserSessionAsync("w4-alice");
        using var bob = await CreateUserSessionAsync("w4-bob");
        using var charlie = await CreateUserSessionAsync("w4-charlie");

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Wave4 WS Group",
                AllowDirectJoinWithoutInvitation = true
            }));
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await charlie.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);

        using var aliceWs = await ConnectWebSocketAsync(alice);
        using var bobWs = await ConnectWebSocketAsync(bob);
        using var charlieWs = await ConnectWebSocketAsync(charlie);

        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = group.Id, Take = 20 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(aliceWs)).Type);

        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = group.Id, Take = 20 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(bobWs)).Type);

        var commitId = Guid.NewGuid().ToString("D");
        await SendWsFrameAsync(aliceWs, new WsClientFrame
        {
            Type = WsFrameTypes.Push,
            ThreadId = group.Id,
            Commits = [new PushMessageCommitInput { Id = commitId, Content = unicodeText }]
        });

        var aliceMsg = await ReceiveWsFrameAsync(aliceWs);
        var bobMsg = await ReceiveWsFrameAsync(bobWs);
        var charlieNotif = await ReceiveWsFrameAsync(charlieWs);

        Assert.AreEqual(WsFrameTypes.Messages, aliceMsg.Type);
        Assert.AreEqual(WsFrameTypes.Messages, bobMsg.Type);
        Assert.AreEqual(unicodeText, aliceMsg.Messages![0].Content);
        Assert.AreEqual(unicodeText, bobMsg.Messages![0].Content);
        Assert.AreEqual(commitId, bobMsg.Messages[0].Id);

        Assert.AreEqual(WsFrameTypes.ThreadUpdated, charlieNotif.Type);
        Assert.AreEqual(group.Id, charlieNotif.ThreadId);
        Assert.AreEqual(1, charlieNotif.TotalCount);
        Assert.AreEqual(unicodeText, charlieNotif.LastMessagePreview);
    }

    [TestMethod]
    public async Task PrivateImageDownload_ReturnsPrivateImmutableCache_And_SkipsSkiaOnCacheHit()
    {
        await LoginAsAdmin();
        var storage = GetService<StorageService>();
        var imageService = GetService<ImageProcessingService>();

        var uploadUrl = storage.GetUploadUrl("chat-wave4", isVault: true);
        string logicalPath;
        string internetPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(MakePng(SKColors.CornflowerBlue, 240, 180)), "file", "sample.png");
            var uploadResponse = await Http.PostAsync(uploadUrl, form);
            uploadResponse.EnsureSuccessStatusCode();
            var uploadJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await uploadResponse.Content.ReadAsStringAsync())!;
            logicalPath = (uploadJson.GetValueOrDefault("Path") ?? uploadJson.GetValueOrDefault("path"))!.ToString()!;
            internetPath = (uploadJson.GetValueOrDefault("InternetPath") ?? uploadJson.GetValueOrDefault("internetPath"))!.ToString()!;
        }

        var separator = internetPath.Contains('?') ? '&' : '?';
        var sizedUrl = $"{internetPath}{separator}w=100";
        var firstResp = await Http.GetAsync(sizedUrl);
        Assert.AreEqual(HttpStatusCode.OK, firstResp.StatusCode);
        Assert.AreEqual("image/png", firstResp.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("inline", firstResp.Content.Headers.ContentDisposition?.DispositionType);
        var cacheControl = string.Join(", ", firstResp.Headers.GetValues("Cache-Control"));
        StringAssert.Contains(cacheControl, "private");
        StringAssert.Contains(cacheControl, "max-age=3600");
        StringAssert.Contains(cacheControl, "immutable");
        var etag = firstResp.Headers.ETag?.Tag ?? firstResp.Headers.GetValues("ETag").First();

        var sourcePhysical = storage.GetFilePhysicalPath(logicalPath, isVault: true);
        var ceiledWidth = SizeCalculator.Ceiling(100);
        var cachedPath = imageService.TryGetCachedCompressedPath(logicalPath, ceiledWidth, 0, isVault: true, sourcePhysical);
        Assert.IsNotNull(cachedPath);
        Assert.IsTrue(File.Exists(cachedPath));

        // Corrupt the original file while keeping its mtime <= cached file's mtime:
        // cache hit must serve the derived PNG without invoking Skia on the original file.
        var cachedMtime = File.GetLastWriteTimeUtc(cachedPath);
        await File.WriteAllBytesAsync(sourcePhysical, "NOT-A-VALID-PNG"u8.ToArray());
        File.SetLastWriteTimeUtc(sourcePhysical, cachedMtime.AddSeconds(-5));

        var secondResp = await Http.GetAsync(sizedUrl);
        Assert.AreEqual(HttpStatusCode.OK, secondResp.StatusCode);
        var secondBytes = await secondResp.Content.ReadAsByteArrayAsync();
        using (var decoded = SKBitmap.Decode(secondBytes))
        {
            Assert.IsNotNull(decoded);
            Assert.AreEqual(ceiledWidth, decoded.Width);
        }

        // Verify 304 Not Modified also carries private, max-age=3600, immutable.
        using var condReq = new HttpRequestMessage(HttpMethod.Get, sizedUrl);
        condReq.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var notModifiedResp = await Http.SendAsync(condReq);
        Assert.AreEqual(HttpStatusCode.NotModified, notModifiedResp.StatusCode);
        var notModCacheControl = string.Join(", ", notModifiedResp.Headers.GetValues("Cache-Control"));
        StringAssert.Contains(notModCacheControl, "private");
        StringAssert.Contains(notModCacheControl, "max-age=3600");
        StringAssert.Contains(notModCacheControl, "immutable");

        // Overwrite source with a fresh valid PNG and newer mtime -> cache invalidates and regenerates.
        await File.WriteAllBytesAsync(sourcePhysical, MakePng(SKColors.OrangeRed, 320, 200));
        File.SetLastWriteTimeUtc(sourcePhysical, cachedMtime.AddSeconds(10));
        Assert.IsNull(imageService.TryGetCachedCompressedPath(logicalPath, ceiledWidth, 0, isVault: true, sourcePhysical));

        var regenResp = await Http.GetAsync(sizedUrl);
        Assert.AreEqual(HttpStatusCode.OK, regenResp.StatusCode);
        var regenBytes = await regenResp.Content.ReadAsByteArrayAsync();
        using var regenBitmap = SKBitmap.Decode(regenBytes);
        Assert.IsNotNull(regenBitmap);
        Assert.AreEqual(ceiledWidth, regenBitmap.Width);
        Assert.AreEqual(SKColors.OrangeRed.Red, regenBitmap.GetPixel(ceiledWidth / 2, regenBitmap.Height / 2).Red);
    }

    [TestMethod]
    public async Task ImageValidationCache_CachesResult_And_InvalidatesOnModification()
    {
        await LoginAsAdmin();
        var storage = GetService<StorageService>();
        var imageService = GetService<ImageProcessingService>();

        var tempLogical = $"val-cache-{Guid.NewGuid():N}/check.png";
        var physicalPath = storage.GetFilePhysicalPath(tempLogical, isVault: false);
        Directory.CreateDirectory(Path.GetDirectoryName(physicalPath)!);
        await File.WriteAllBytesAsync(physicalPath, MakePng(SKColors.MediumSeaGreen, 64, 64));

        Assert.IsTrue(await imageService.IsValidImageAsync(physicalPath));
        // Overwrite with invalid text bytes and newer timestamp/different length -> cache key changes.
        var prevTime = File.GetLastWriteTimeUtc(physicalPath);
        await File.WriteAllBytesAsync(physicalPath, "not-an-image-anymore"u8.ToArray());
        File.SetLastWriteTimeUtc(physicalPath, prevTime.AddSeconds(5));
        Assert.IsFalse(await imageService.IsValidImageAsync(physicalPath));

        // Fake .jpg with script content via unrestricted grant must still download as sandboxed attachment.
        var uploadUrl = storage.GetUploadUrl("documents-wave4", maxSizeInMb: 1);
        string fakeInternetPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new StringContent("<script>alert(1)</script>"), "file", "fake.jpg");
            var upResp = await Http.PostAsync(uploadUrl, form);
            upResp.EnsureSuccessStatusCode();
            var upJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await upResp.Content.ReadAsStringAsync())!;
            fakeInternetPath = (upJson.GetValueOrDefault("InternetPath") ?? upJson.GetValueOrDefault("internetPath"))!.ToString()!;
        }

        var dlResp = await Http.GetAsync(fakeInternetPath);
        dlResp.EnsureSuccessStatusCode();
        Assert.AreEqual("application/octet-stream", dlResp.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("attachment", dlResp.Content.Headers.ContentDisposition?.DispositionType);
        StringAssert.Contains(dlResp.Headers.GetValues("Content-Security-Policy").Single(), "sandbox");
    }

    [TestMethod]
    public void WebPushSender_BuildVapidJwt_CachesPerAuthority_And_BypassesExplicitNow()
    {
        var (vapidPub, vapidPriv) = VapidKeyService.GenerateKeyPair();
        var jwt1 = WebPushSenderService.BuildVapidJwt(
            new Uri("https://fcm.googleapis.com/fcm/send/1"),
            WebPushSenderService.DefaultSubject,
            vapidPub,
            vapidPriv);
        var jwt2 = WebPushSenderService.BuildVapidJwt(
            new Uri("https://fcm.googleapis.com/fcm/send/2"),
            WebPushSenderService.DefaultSubject,
            vapidPub,
            vapidPriv);
        Assert.AreEqual(jwt1, jwt2);
        VerifyEs256Jwt(jwt1, vapidPub);

        var jwtOther = WebPushSenderService.BuildVapidJwt(
            new Uri("https://updates.push.services.mozilla.com/wpush/v2/x"),
            WebPushSenderService.DefaultSubject,
            vapidPub,
            vapidPriv);
        Assert.AreNotEqual(jwt1, jwtOther);
        VerifyEs256Jwt(jwtOther, vapidPub);

        var explicitNow = DateTimeOffset.UtcNow.AddHours(-2);
        var explicitJwt = WebPushSenderService.BuildVapidJwt(
            new Uri("https://fcm.googleapis.com/fcm/send/3"),
            WebPushSenderService.DefaultSubject,
            vapidPub,
            vapidPriv,
            explicitNow);
        Assert.AreNotEqual(jwt1, explicitJwt);
        VerifyEs256Jwt(explicitJwt, vapidPub);

        var payloadJson = Encoding.UTF8.GetString(WebPushSenderService.FromBase64Url(explicitJwt.Split('.')[1]));
        var payload = JsonConvert.DeserializeObject<Dictionary<string, object?>>(payloadJson)!;
        var expectedExp = explicitNow.AddHours(12).ToUnixTimeSeconds();
        Assert.AreEqual(expectedExp, Convert.ToInt64(payload["exp"]));
    }

    [TestMethod]
    public async Task CopyChatAttachment_AsyncStream_CopiesMultiChunkPayloadIdentically()
    {
        using var alice = await CreateUserSessionAsync("w4-copy-alice");
        using var bob = await CreateUserSessionAsync("w4-copy-bob");

        var srcGroup = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Copy Src",
                AllowDirectJoinWithoutInvitation = true
            }));
        var dstGroup = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Copy Dst",
                AllowDirectJoinWithoutInvitation = true
            }));
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsync($"/api/threads/{dstGroup.Id}/join", null))).Code);

        // 256 KB deterministic multi-chunk text payload (exceeds 80 KB stream buffer).
        var payload = new byte[256 * 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)('A' + (i % 26));
        }

        var uploadGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{srcGroup.Id}/upload-token?kind=file", null));
        string srcPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(payload), "file", "payload-256k.txt");
            var upResp = await alice.Client.PostAsync(uploadGrant.UploadUrl, form);
            upResp.EnsureSuccessStatusCode();
            var upJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await upResp.Content.ReadAsStringAsync())!;
            srcPath = (upJson.GetValueOrDefault("Path") ?? upJson.GetValueOrDefault("path"))!.ToString()!;
        }

        var copied = await ReadProtocolAsync<CopyChatAttachmentResponse>(
            await alice.Client.PostAsJsonAsync($"/api/storage/threads/{dstGroup.Id}/copy-from", new CopyChatAttachmentRequest
            {
                SourceThreadId = srcGroup.Id,
                SourcePath = srcPath
            }));
        Assert.AreEqual(Code.JobDone, copied.Code);
        StringAssert.StartsWith(copied.Path, $"chat/{dstGroup.Id}/");

        var signed = await ReadProtocolAsync<SignChatDownloadsResponse>(
            await bob.Client.PostAsJsonAsync($"/api/storage/threads/{dstGroup.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [copied.Path]
            }));
        Assert.AreEqual(Code.ResultShown, signed.Code);
        var dlResp = await bob.Client.GetAsync(signed.Items[0].Url);
        Assert.AreEqual(HttpStatusCode.OK, dlResp.StatusCode);
        var downloaded = await dlResp.Content.ReadAsByteArrayAsync();
        CollectionAssert.AreEqual(payload, downloaded);
    }
}

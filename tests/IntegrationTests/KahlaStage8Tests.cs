using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Controllers.Api;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Push;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaStage8Tests : TestBase
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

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
        var raw = await response.Content.ReadAsStringAsync();
        var parsed = JsonConvert.DeserializeObject<T>(raw);
        Assert.IsNotNull(parsed, $"Failed to deserialize ({response.StatusCode}): {raw}");
        return parsed;
    }

    private static byte[] MakePng(SKColor color)
    {
        using var bitmap = new SKBitmap(20, 20);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [TestMethod]
    public void WebPushRfc8291EncryptDecryptRoundTripAndVapidJwtVerify()
    {
        // Generate subscriber P-256 ECDH keypair + 16-byte auth secret
        using var subEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var subParams = subEcdh.ExportParameters(includePrivateParameters: true);
        var subPubBytes = new byte[65];
        subPubBytes[0] = 0x04;
        Buffer.BlockCopy(subParams.Q.X!, 0, subPubBytes, 1 + (32 - subParams.Q.X!.Length), subParams.Q.X!.Length);
        Buffer.BlockCopy(subParams.Q.Y!, 0, subPubBytes, 33 + (32 - subParams.Q.Y!.Length), subParams.Q.Y!.Length);
        var subPubB64 = WebPushSenderService.ToBase64Url(subPubBytes);
        var subPrivB64 = WebPushSenderService.ToBase64Url(subParams.D!);
        var authB64 = WebPushSenderService.ToBase64Url(RandomNumberGenerator.GetBytes(16));

        const string originalJson = "{\"title\":\"Kahla\",\"body\":\"High-speed rail test!\",\"threadId\":42}";
        var wireBody = WebPushSenderService.EncryptAes128GcmPayload(Encoding.UTF8.GetBytes(originalJson), subPubB64, authB64);
        var decryptedBytes = WebPushSenderService.DecryptAes128GcmPayload(wireBody, subPubB64, subPrivB64, authB64);
        Assert.AreEqual(originalJson, Encoding.UTF8.GetString(decryptedBytes));

        // RFC 8292 ES256 VAPID JWT signature verification
        var (vapidPub, vapidPriv) = VapidKeyService.GenerateKeyPair();
        var jwt = WebPushSenderService.BuildVapidJwt(
            new Uri("https://fcm.googleapis.com"),
            WebPushSenderService.DefaultSubject,
            vapidPub,
            vapidPriv);
        var parts = jwt.Split('.');
        Assert.HasCount(3, parts);
        var pubBytes = WebPushSenderService.FromBase64Url(vapidPub);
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
    public void WebPushEndpointValidatorBlocksSsrfTargets()
    {
        Assert.IsTrue(WebPushSenderService.IsAllowedEndpoint("https://fcm.googleapis.com/fcm/send/abc123"));
        Assert.IsTrue(WebPushSenderService.IsAllowedEndpoint("https://updates.push.services.mozilla.com/wpush/v2/xyz"));
        Assert.IsFalse(WebPushSenderService.IsAllowedEndpoint("http://fcm.googleapis.com/fcm/send/abc"));
        Assert.IsFalse(WebPushSenderService.IsAllowedEndpoint("https://localhost/push"));
        Assert.IsFalse(WebPushSenderService.IsAllowedEndpoint("https://127.0.0.1/push"));
        Assert.IsFalse(WebPushSenderService.IsAllowedEndpoint("https://10.0.0.5/push"));
        Assert.IsFalse(WebPushSenderService.IsAllowedEndpoint("https://192.168.1.10/push"));
        Assert.IsFalse(WebPushSenderService.IsAllowedEndpoint("https://169.254.169.254/latest/meta-data"));
        Assert.IsFalse(WebPushSenderService.IsAllowedEndpoint("https://service.local/push"));
    }

    [TestMethod]
    public async Task WebPushSenderClassifiesDeliveredAndGoneOutcomes()
    {
        var (vapidPub, vapidPriv) = VapidKeyService.GenerateKeyPair();
        using var subEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var subParams = subEcdh.ExportParameters(includePrivateParameters: false);
        var subPubBytes = new byte[65];
        subPubBytes[0] = 0x04;
        Buffer.BlockCopy(subParams.Q.X!, 0, subPubBytes, 1 + (32 - subParams.Q.X!.Length), subParams.Q.X!.Length);
        Buffer.BlockCopy(subParams.Q.Y!, 0, subPubBytes, 33 + (32 - subParams.Q.Y!.Length), subParams.Q.Y!.Length);
        var p256dh = WebPushSenderService.ToBase64Url(subPubBytes);
        var auth = WebPushSenderService.ToBase64Url(RandomNumberGenerator.GetBytes(16));

        var handler = new StubHttpMessageHandler(req =>
        {
            Assert.IsNotNull(req.Headers.Authorization);
            Assert.AreEqual("vapid", req.Headers.Authorization.Scheme);
            return req.RequestUri!.AbsolutePath.Contains("gone", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.Gone)
                : new HttpResponseMessage(HttpStatusCode.Created);
        });
        var logger = LoggerFactory.Create(_ => { }).CreateLogger<WebPushSenderService>();
        var sender = new WebPushSenderService(new StubHttpClientFactory(handler), logger);

        var okDevice = new Device
        {
            Name = "Chrome",
            IpAddress = "1.2.3.4",
            OwnerId = "u1",
            PushEndpoint = "https://fcm.googleapis.com/fcm/send/ok",
            PushP256Dh = p256dh,
            PushAuth = auth
        };
        var goneDevice = new Device
        {
            Name = "Old Firefox",
            IpAddress = "1.2.3.4",
            OwnerId = "u1",
            PushEndpoint = "https://fcm.googleapis.com/fcm/send/gone",
            PushP256Dh = p256dh,
            PushAuth = auth
        };

        Assert.AreEqual(WebPushSendOutcome.Delivered, await sender.SendAsync(okDevice, "{}", vapidPub, vapidPriv));
        Assert.AreEqual(WebPushSendOutcome.Gone, await sender.SendAsync(goneDevice, "{}", vapidPub, vapidPriv));
    }

    [TestMethod]
    public async Task CrossThreadVaultCopyAndShareTargetAndDeviceTestPushValidation()
    {
        var (alice, _) = await CreateUserSessionAsync("s8a");
        var (bob, _) = await CreateUserSessionAsync("s8b");
        using (alice)
        using (bob)
        {
            // Share target auth + redirect check
            var unauth = await Http.GetAsync("/app/share-target?title=Hi&url=https://aiursoft.com");
            Assert.AreEqual(HttpStatusCode.Redirect, unauth.StatusCode);
            StringAssert.Contains(unauth.Headers.Location!.ToString(), "/Account/Login");

            var authedShare = await alice.GetAsync("/app/share-target?title=Hi&url=https://aiursoft.com");
            Assert.AreEqual(HttpStatusCode.Redirect, authedShare.StatusCode);
            Assert.AreEqual("/app#/share?title=Hi&url=https%3A%2F%2Faiursoft.com", authedShare.Headers.Location!.ToString());

            // Invite landing link auth + redirect check
            var unauthInvite = await Http.GetAsync("/app/invite?token=demo-token");
            Assert.AreEqual(HttpStatusCode.Redirect, unauthInvite.StatusCode);
            StringAssert.Contains(unauthInvite.Headers.Location!.ToString(), "/Account/Login");
            StringAssert.Contains(Uri.UnescapeDataString(unauthInvite.Headers.Location!.ToString()), "/app/invite");

            var authedInvite = await alice.GetAsync("/app/invite?token=demo-token");
            Assert.AreEqual(HttpStatusCode.Redirect, authedInvite.StatusCode);
            Assert.AreEqual("/app#/invite?token=demo-token", authedInvite.Headers.Location!.ToString());

            var blankInvite = await alice.GetAsync("/app/invite?token=%20");
            Assert.AreEqual(HttpStatusCode.Redirect, blankInvite.StatusCode);
            Assert.AreEqual("/app#/discover", blankInvite.Headers.Location!.ToString());

            // Devices endpoint blocks SSRF endpoint and handles zero-device test-push cleanly
            var badReg = await ReadProtocolAsync<AiurResponse>(
                await alice.PostAsJsonAsync("/api/devices", new RegisterDeviceRequest
                {
                    Name = "Localhost",
                    PushEndpoint = "http://127.0.0.1/push",
                    PushP256Dh = "AAAA",
                    PushAuth = "BBBB"
                }));
            Assert.AreEqual(Code.InvalidInput, badReg.Code);

            var emptyTestPush = await ReadProtocolAsync<TestPushResponse>(
                await alice.PostAsync("/api/devices/test-push", null));
            Assert.AreEqual(Code.ResultShown, emptyTestPush.Code);
            Assert.AreEqual(0, emptyTestPush.Attempted);

            // Create Source + Target groups, upload PNG to Source
            var srcGroup = await ReadProtocolAsync<ThreadDetailResponse>(
                await alice.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Source Group",
                    AllowDirectJoinWithoutInvitation = true
                }));
            var dstGroup = await ReadProtocolAsync<ThreadDetailResponse>(
                await alice.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Target Group",
                    AllowDirectJoinWithoutInvitation = true
                }));
            Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
                await bob.PostAsync($"/api/threads/{dstGroup.Id}/join", null))).Code);

            var uploadGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
                await alice.PostAsync($"/api/storage/threads/{srcGroup.Id}/upload-token?kind=image", null));
            string srcPath;
            using (var form = new MultipartFormDataContent())
            {
                form.Add(new ByteArrayContent(MakePng(SKColors.DeepSkyBlue)), "file", "diagram.png");
                var upResp = await alice.PostAsync(uploadGrant.UploadUrl, form);
                upResp.EnsureSuccessStatusCode();
                var upJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await upResp.Content.ReadAsStringAsync())!;
                srcPath = (upJson.GetValueOrDefault("Path") ?? upJson.GetValueOrDefault("path"))!.ToString()!;
            }

            // Bob (not a member of srcGroup) cannot copy from srcGroup
            var bobDenied = await ReadProtocolAsync<AiurResponse>(
                await bob.PostAsJsonAsync($"/api/storage/threads/{dstGroup.Id}/copy-from", new CopyChatAttachmentRequest
                {
                    SourceThreadId = srcGroup.Id,
                    SourcePath = srcPath
                }));
            Assert.AreEqual(Code.Unauthorized, bobDenied.Code);

            // Path mismatch rejected
            var mismatchDenied = await ReadProtocolAsync<AiurResponse>(
                await alice.PostAsJsonAsync($"/api/storage/threads/{dstGroup.Id}/copy-from", new CopyChatAttachmentRequest
                {
                    SourceThreadId = dstGroup.Id,
                    SourcePath = srcPath
                }));
            Assert.AreEqual(Code.Unauthorized, mismatchDenied.Code);

            // Alice copies into dstGroup -> isolated path under chat/{dstGroup.Id}/
            var copied = await ReadProtocolAsync<CopyChatAttachmentResponse>(
                await alice.PostAsJsonAsync($"/api/storage/threads/{dstGroup.Id}/copy-from", new CopyChatAttachmentRequest
                {
                    SourceThreadId = srcGroup.Id,
                    SourcePath = srcPath
                }));
            Assert.AreEqual(Code.JobDone, copied.Code);
            Assert.AreEqual(dstGroup.Id, copied.TargetThreadId);
            StringAssert.StartsWith(copied.Path, $"chat/{dstGroup.Id}/");

            // Dissolve source thread; Bob can still sign & download the copied file in dstGroup
            Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
                await alice.DeleteAsync($"/api/threads/{srcGroup.Id}"))).Code);

            var signed = await ReadProtocolAsync<SignChatDownloadsResponse>(
                await bob.PostAsJsonAsync($"/api/storage/threads/{dstGroup.Id}/sign-download", new SignChatDownloadsRequest
                {
                    Paths = [copied.Path]
                }));
            Assert.AreEqual(Code.ResultShown, signed.Code);
            Assert.HasCount(1, signed.Items);
            var dlResp = await bob.GetAsync(signed.Items[0].Url);
            Assert.AreEqual(HttpStatusCode.OK, dlResp.StatusCode);

            // Confirm no stray devices persisted in DB
            using var scope = Server!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            Assert.IsFalse(await db.Devices.AnyAsync());
        }
    }

    [TestMethod]
    public async Task TestPushDispatchesConcurrentlyAndWebPushHttpClientTimeoutIsFiveSeconds()
    {
        using var scope = Server!.Services.CreateScope();
        var httpFactory = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>();
        using var configuredClient = httpFactory.CreateClient("WebPush");
        Assert.AreEqual(TimeSpan.FromSeconds(5), configuredClient.Timeout);

        var (alice, aliceId) = await CreateUserSessionAsync("s8p");
        using (alice)
        {
            using var subEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var subParams = subEcdh.ExportParameters(includePrivateParameters: false);
            var subPubBytes = new byte[65];
            subPubBytes[0] = 0x04;
            Buffer.BlockCopy(subParams.Q.X!, 0, subPubBytes, 1 + (32 - subParams.Q.X!.Length), subParams.Q.X!.Length);
            Buffer.BlockCopy(subParams.Q.Y!, 0, subPubBytes, 33 + (32 - subParams.Q.Y!.Length), subParams.Q.Y!.Length);
            var p256dh = WebPushSenderService.ToBase64Url(subPubBytes);
            var auth = WebPushSenderService.ToBase64Url(RandomNumberGenerator.GetBytes(16));

            var endpoints = new[]
            {
                "https://fcm.googleapis.com/fcm/send/ok-1",
                "https://fcm.googleapis.com/fcm/send/ok-2",
                "https://fcm.googleapis.com/fcm/send/gone-1",
                "https://fcm.googleapis.com/fcm/send/err-1"
            };
            foreach (var endpoint in endpoints)
            {
                var reg = await ReadProtocolAsync<AiurResponse>(
                    await alice.PostAsJsonAsync("/api/devices", new RegisterDeviceRequest
                    {
                        Name = "Test Chrome",
                        PushEndpoint = endpoint,
                        PushP256Dh = p256dh,
                        PushAuth = auth
                    }));
                Assert.AreEqual(Code.JobDone, reg.Code);
            }

            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<User>>();
            var vapidKeyService = scope.ServiceProvider.GetRequiredService<VapidKeyService>();
            var pushDeviceRegistry = scope.ServiceProvider.GetRequiredService<PushDeviceRegistryService>();
            var user = await userManager.FindByIdAsync(aliceId);
            Assert.IsNotNull(user);

            var handler = new AsyncStubHttpMessageHandler(async (req, ct) =>
            {
                await Task.Delay(250, ct);
                var path = req.RequestUri!.AbsolutePath;
                if (path.Contains("gone-", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.Gone);
                }

                if (path.Contains("err-", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }

                return new HttpResponseMessage(HttpStatusCode.Created);
            });
            var logger = LoggerFactory.Create(_ => { }).CreateLogger<WebPushSenderService>();
            var sender = new WebPushSenderService(new StubHttpClientFactory(handler), logger);
            var controller = new DevicesApiController(db, userManager, vapidKeyService, sender, pushDeviceRegistry)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        RequestServices = scope.ServiceProvider,
                        User = await signInManager.CreateUserPrincipalAsync(user)
                    }
                }
            };

            try
            {
                var sw = Stopwatch.StartNew();
                var actionResult = await controller.TestPush(CancellationToken.None);
                sw.Stop();

                var jsonResult = actionResult as JsonResult;
                Assert.IsNotNull(jsonResult);
                var response = jsonResult.Value as TestPushResponse;
                Assert.IsNotNull(response);
                Assert.AreEqual(Code.JobDone, response.Code);
                Assert.AreEqual(4, response.Attempted);
                Assert.AreEqual(2, response.Delivered);
                Assert.AreEqual(1, response.Pruned);
                Assert.IsLessThan(900, sw.ElapsedMilliseconds, $"Expected parallel dispatch (<900ms for 4x250ms), took {sw.ElapsedMilliseconds}ms.");
                Assert.AreEqual(3, await db.Devices.CountAsync(d => d.OwnerId == aliceId));
            }
            finally
            {
                var leftover = await db.Devices.Where(d => d.OwnerId == aliceId).ToListAsync();
                if (leftover.Count > 0)
                {
                    db.Devices.RemoveRange(leftover);
                    await db.SaveChangesAsync();
                    await pushDeviceRegistry.RefreshUserAsync(aliceId, db);
                }
            }
        }
    }
}

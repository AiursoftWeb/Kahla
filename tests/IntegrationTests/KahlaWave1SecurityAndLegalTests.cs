using System.Net;
using System.Net.WebSockets;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Controllers.Api;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Authentication;
using Aiursoft.Kahla.Services.BackgroundJobs;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Moderation;
using Aiursoft.Kahla.Services.Push;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaWave1SecurityAndLegalTests : TestBase
{
    private sealed class UserSession(HttpClient client, CookieContainer cookies, string userId) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public CookieContainer Cookies { get; } = cookies;
        public string UserId { get; } = userId;

        public void Dispose() => Client.Dispose();
    }

    private sealed class FilesUploadResult
    {
        public string Path { get; init; } = string.Empty;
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
        Assert.IsTrue(tokenMatch.Success);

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
        var meJson = JsonConvert.DeserializeAnonymousType(await meResp.Content.ReadAsStringAsync(), new { id = "" })!;
        return new UserSession(client, cookies, meJson.id);
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        var parsed = JsonConvert.DeserializeObject<T>(json);
        Assert.IsNotNull(parsed, $"Failed to parse JSON (HTTP {(int)response.StatusCode}): {json}");
        return parsed;
    }

    private static byte[] CreatePngBytes(int width = 32, int height = 32)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Crimson);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private Uri BuildWsUri()
    {
        var baseUri = Http.BaseAddress!;
        return new Uri($"ws://{baseUri.Host}:{baseUri.Port}/api/ws");
    }

    [TestMethod]
    public async Task ImageResizeNeverUpscalesAndCapsAt2048()
    {
        using var alice = await CreateUserSessionAsync("imgcap");
        var grant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync("/api/storage/avatar/upload-token", null));
        Assert.AreEqual(Code.ResultShown, grant.Code);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(CreatePngBytes()), "file", "small.png");
        var uploadResp = await alice.Client.PostAsync(grant.UploadUrl, form);
        uploadResp.EnsureSuccessStatusCode();
        var uploaded = JsonConvert.DeserializeObject<FilesUploadResult>(await uploadResp.Content.ReadAsStringAsync())!;

        // Request an extreme upscale (?w=16384&square=true) anonymously
        var downloadResp = await Http.GetAsync($"/download/{uploaded.Path}?w=16384&square=true");
        downloadResp.EnsureSuccessStatusCode();
        var bytes = await downloadResp.Content.ReadAsByteArrayAsync();
        using var decoded = SKBitmap.Decode(bytes);
        Assert.IsNotNull(decoded);
        Assert.IsLessThanOrEqualTo(ImageProcessingService.MaxUpscaleDimension, decoded.Width, "Small image upscale must stay capped at MaxUpscaleDimension (256px).");
        Assert.IsLessThanOrEqualTo(ImageProcessingService.MaxUpscaleDimension, decoded.Height, "Small image upscale must stay capped at MaxUpscaleDimension (256px).");
    }

    [TestMethod]
    public async Task WebPushBlocksPrivateCgnatMulticastIpsAndEnforces20DeviceLimit()
    {
        // P0-2 IP checks (loopback, private, CGNAT/Tailscale, multicast, IPv6 ULA)
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("127.0.0.1")));
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("10.0.0.1")));
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("100.64.0.1")));
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("100.127.255.254")));
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("169.254.169.254")));
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("224.0.0.1")));
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("fc00::1")));
        Assert.IsTrue(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("ff02::1")));
        Assert.IsFalse(WebPushSenderService.IsDisallowedIp(IPAddress.Parse("142.250.180.78")));

        using var alice = await CreateUserSessionAsync("devcap");
        for (var i = 0; i < DevicesApiController.MaxDevicesPerUser; i++)
        {
            var resp = await ReadProtocolAsync<AiurValue<long>>(await alice.Client.PostAsJsonAsync("/api/devices", new RegisterDeviceRequest
            {
                Name = $"Device-{i}",
                PushEndpoint = $"https://fcm.googleapis.com/fcm/send/token-{i}",
                PushP256Dh = "BEl62iUYgUivxIkv69yViEuiBIa-Ib9-SkvMeAtA3LFgDzkrxZJjSgSnfckjBJuBkr3qBUYIHBQFLXYp5Nksh8U",
                PushAuth = "tBHItJI5svbpez7KI4CCXg"
            }));
            Assert.AreEqual(Code.JobDone, resp.Code, $"Device {i} registration failed: {resp.Message}");
        }

        // 21st distinct device must be rejected
        var overflow = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsJsonAsync("/api/devices", new RegisterDeviceRequest
        {
            Name = "Device-Overflow",
            PushEndpoint = "https://fcm.googleapis.com/fcm/send/token-overflow",
            PushP256Dh = "BEl62iUYgUivxIkv69yViEuiBIa-Ib9-SkvMeAtA3LFgDzkrxZJjSgSnfckjBJuBkr3qBUYIHBQFLXYp5Nksh8U",
            PushAuth = "tBHItJI5svbpez7KI4CCXg"
        }));
        Assert.AreEqual(Code.InvalidInput, overflow.Code);
    }

    [TestMethod]
    public async Task WebSocketRejectsCrossOriginAndEnforcesConcurrentSessionCap()
    {
        using var alice = await CreateUserSessionAsync("wssec");
        var wsUri = BuildWsUri();
        var cookieHeader = alice.Cookies.GetCookieHeader(Http.BaseAddress!);

        // Cross-subdomain / cross-origin Origin header must be rejected with 403
        using (var evilWs = new ClientWebSocket())
        {
            evilWs.Options.SetRequestHeader("Cookie", cookieHeader);
            evilWs.Options.SetRequestHeader("Origin", "https://evil.aiursoft.com");
            var ex = await Assert.ThrowsAsync<WebSocketException>(async () =>
                await evilWs.ConnectAsync(wsUri, CancellationToken.None));
            Assert.Contains("403", ex.Message);
        }

        // Open MaxSessionsPerUser same-origin sockets -> all succeed; 11th must fail with 429
        var openSockets = new List<ClientWebSocket>();
        try
        {
            var sameOrigin = Http.BaseAddress!.GetLeftPart(UriPartial.Authority);
            for (var i = 0; i < KahlaRealtimeHub.MaxSessionsPerUser; i++)
            {
                var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("Cookie", cookieHeader);
                ws.Options.SetRequestHeader("Origin", sameOrigin);
                await ws.ConnectAsync(wsUri, CancellationToken.None);
                openSockets.Add(ws);
            }

            using var extraWs = new ClientWebSocket();
            extraWs.Options.SetRequestHeader("Cookie", cookieHeader);
            extraWs.Options.SetRequestHeader("Origin", sameOrigin);
            var capEx = await Assert.ThrowsAsync<WebSocketException>(async () =>
                await extraWs.ConnectAsync(wsUri, CancellationToken.None));
            Assert.Contains("429", capEx.Message);
        }
        finally
        {
            foreach (var ws in openSockets)
            {
                try
                {
                    if (ws.State == WebSocketState.Open)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "test", CancellationToken.None);
                    }
                }
                catch
                {
                    // Ignore close errors.
                }

                ws.Dispose();
            }
        }
    }

    [TestMethod]
    public void WebSocketOriginValidationHandlesReverseProxyAndBlocksDowngradeAndCrossOrigin()
    {
        static HttpRequest BuildRequest(string scheme, string host, string? origin, string? forwardedProto = null)
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = scheme;
            context.Request.Host = new HostString(host);
            if (origin != null)
            {
                context.Request.Headers.Origin = origin;
            }

            if (forwardedProto != null)
            {
                context.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
            }

            return context.Request;
        }

        // Same-origin HTTPS behind reverse proxy (Caddy/Cloudflare -> plain HTTP Kestrel)
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.aiursoft.com", "https://kahla.aiursoft.com", "https")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.aiursoft.com", "https://kahla.aiursoft.com", "https, http")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.aiursoft.com", "https://kahla.aiursoft.com", "wss")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.aiursoft.com:443", "https://kahla.aiursoft.com", "https")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.aiursoft.com", "https://kahla.aiursoft.com")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", "https://kahla.aiursoft.com")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", "https://kahla.aiursoft.com:443")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com:443", "https://kahla.aiursoft.com")));

        // Local plain-HTTP development (including default port :80 normalization) / native client without Origin
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.local", "http://kahla.local")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.local:80", "http://kahla.local")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.local", "http://kahla.local:80")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "localhost:5000", "http://localhost:5000")));
        Assert.IsTrue(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", null)));

        // HTTP downgrade must be strictly blocked when request is HTTPS (direct or proxied)
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.aiursoft.com", "http://kahla.aiursoft.com", "https")));
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", "http://kahla.aiursoft.com")));

        // Cross-subdomain, cross-domain, cross-port, and invalid origins must be strictly blocked
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "kahla.aiursoft.com", "https://evil.aiursoft.com", "https")));
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", "https://evil.com")));
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", "https://kahla.aiursoft.com:8443")));
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("http", "localhost:5000", "http://localhost:5001")));
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", "null")));
        Assert.IsFalse(WebSocketApiController.IsAllowedWebSocketOrigin(
            BuildRequest("https", "kahla.aiursoft.com", "javascript:alert(1)")));
    }

    [TestMethod]
    public async Task WebSocketAllowsReverseProxiedHttpsOriginAndRejectsHttpDowngradeEndToEnd()
    {
        using var alice = await CreateUserSessionAsync("wsproxy");
        var wsUri = BuildWsUri();
        var cookieHeader = alice.Cookies.GetCookieHeader(Http.BaseAddress!);

        // 1. Reverse-proxied HTTPS origin (single hop X-Forwarded-Proto: https) must connect
        using (var proxiedWs = new ClientWebSocket())
        {
            proxiedWs.Options.SetRequestHeader("Cookie", cookieHeader);
            proxiedWs.Options.SetRequestHeader("X-Forwarded-Proto", "https");
            proxiedWs.Options.SetRequestHeader("X-Forwarded-Host", "kahla.aiursoft.com");
            proxiedWs.Options.SetRequestHeader("Origin", "https://kahla.aiursoft.com");
            await proxiedWs.ConnectAsync(wsUri, CancellationToken.None);
            Assert.AreEqual(WebSocketState.Open, proxiedWs.State);
            await proxiedWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }

        // 2. Multi-hop Cloudflare -> Caddy (X-Forwarded-Proto: https, http) must also connect
        using (var multiHopWs = new ClientWebSocket())
        {
            multiHopWs.Options.SetRequestHeader("Cookie", cookieHeader);
            multiHopWs.Options.SetRequestHeader("X-Forwarded-Proto", "https, http");
            multiHopWs.Options.SetRequestHeader("X-Forwarded-Host", "kahla.aiursoft.com");
            multiHopWs.Options.SetRequestHeader("Origin", "https://kahla.aiursoft.com");
            await multiHopWs.ConnectAsync(wsUri, CancellationToken.None);
            Assert.AreEqual(WebSocketState.Open, multiHopWs.State);
            await multiHopWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }

        // 3. Insecure HTTP downgrade Origin against proxied HTTPS must be rejected with 403
        using (var downgradeWs = new ClientWebSocket())
        {
            downgradeWs.Options.SetRequestHeader("Cookie", cookieHeader);
            downgradeWs.Options.SetRequestHeader("X-Forwarded-Proto", "https");
            downgradeWs.Options.SetRequestHeader("X-Forwarded-Host", "kahla.aiursoft.com");
            downgradeWs.Options.SetRequestHeader("Origin", "http://kahla.aiursoft.com");
            var ex = await Assert.ThrowsAsync<WebSocketException>(async () =>
                await downgradeWs.ConnectAsync(wsUri, CancellationToken.None));
            Assert.Contains("403", ex.Message);
        }

        // 4. Cross-subdomain Origin against proxied HTTPS must still be rejected with 403
        using (var crossSubdomainWs = new ClientWebSocket())
        {
            crossSubdomainWs.Options.SetRequestHeader("Cookie", cookieHeader);
            crossSubdomainWs.Options.SetRequestHeader("X-Forwarded-Proto", "https");
            crossSubdomainWs.Options.SetRequestHeader("X-Forwarded-Host", "kahla.aiursoft.com");
            crossSubdomainWs.Options.SetRequestHeader("Origin", "https://evil.aiursoft.com");
            var ex = await Assert.ThrowsAsync<WebSocketException>(async () =>
                await crossSubdomainWs.ConnectAsync(wsUri, CancellationToken.None));
            Assert.Contains("403", ex.Message);
        }
    }

    [TestMethod]
    public async Task ReportSurvivesTargetDeletionAndEvidenceHoldSurvivesDissolveAndCleanup()
    {
        using var alice = await CreateUserSessionAsync("repali");
        using var bob = await CreateUserSessionAsync("repbob");

        // Bind a synthetic OIDC login to Bob so snapshot captures salted OIDC hash
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var bobUser = await userManager.FindByIdAsync(bob.UserId);
            Assert.IsNotNull(bobUser);
            await userManager.AddLoginAsync(bobUser, new UserLoginInfo("OpenIdConnect", "oidc-sub-bob-999", "OpenIdConnect"));
        }

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Evidence Test Room",
                AllowDirectJoinWithoutInvitation = true
            }));
        Assert.AreEqual(Code.ResultShown, group.Code);

        var bobJoin = await ReadProtocolAsync<AiurResponse>(await bob.Client.PostAsync($"/api/threads/{group.Id}/join", null));
        Assert.AreEqual(Code.JobDone, bobJoin.Code);

        // Bob uploads a Vault attachment
        var grant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await bob.Client.PostAsync($"/api/storage/threads/{group.Id}/upload-token?kind=image", null));
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(CreatePngBytes()), "file", "illegal.png");
        var uploadResp = await bob.Client.PostAsync(grant.UploadUrl, form);
        uploadResp.EnsureSuccessStatusCode();
        var uploaded = JsonConvert.DeserializeObject<FilesUploadResult>(await uploadResp.Content.ReadAsStringAsync())!;

        // Alice reports Bob referencing the thread, message offset, and attachment
        var reportResp = await ReadProtocolAsync<AiurValue<int>>(
            await alice.Client.PostAsJsonAsync("/api/reports", new CreateReportRequest
            {
                TargetUserId = bob.UserId,
                TargetThreadId = group.Id,
                TargetMessageOffset = 0,
                TargetAttachmentPath = uploaded.Path,
                Reason = "Severe abuse with attachment evidence"
            }));
        Assert.AreEqual(Code.JobDone, reportResp.Code);
        var reportId = reportResp.Value;

        // Admin quarantines the attachment into Vault/legal-hold/{reportId}/
        await LoginAsAdmin();
        var quarantineResp = await PostForm("/Reports/QuarantineEvidence", new Dictionary<string, string>
        {
            ["id"] = reportId.ToString(),
            ["legalHold"] = "true"
        });
        AssertRedirect(quarantineResp, "/Reports?filter=pending");

        // Original chat Vault file must be deleted immediately so ordinary members lose access
        var signAfterQuarantine = await ReadProtocolAsync<SignChatDownloadsResponse>(
            await alice.Client.PostAsJsonAsync($"/api/storage/threads/{group.Id}/sign-download", new SignChatDownloadsRequest
            {
                Paths = [uploaded.Path]
            }));
        Assert.IsTrue(signAfterQuarantine.Items.Single().Expired, "Original attachment must no longer be downloadable after quarantine.");

        // Bob deletes his own account -> Report & immutable snapshots & EvidenceHold must survive!
        var deletePage = await bob.Client.GetAsync("/Manage/DeleteAccount");
        deletePage.EnsureSuccessStatusCode();
        var deleteHtml = await deletePage.Content.ReadAsStringAsync();
        Assert.Contains("Deleted User", deleteHtml);
        Assert.Contains("GDPR Article 17(3)(b)/(e)", deleteHtml);
        var csrfMatch = Regex.Match(deleteHtml, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(csrfMatch.Success);
        var deletePost = await bob.Client.PostAsync("/Manage/DeleteAccountPost", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrfMatch.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, deletePost.StatusCode);

        // Admin cannot dissolve the thread while LegalHold is active -> redirected back to Details
        var blockedDissolve = await PostForm("/Threads/Dissolve", new Dictionary<string, string>
        {
            ["id"] = group.Id.ToString()
        });
        AssertRedirect(blockedDissolve, $"/Threads/Details/{group.Id}");

        // Once moderator releases LegalHold on the report, dissolving the thread succeeds AND
        // the already-quarantined EvidenceHold file in Vault/legal-hold/ STILL survives dissolve + cleanup job!
        var releaseHold = await PostForm("/Reports/UpdateStatus", new Dictionary<string, string>
        {
            ["id"] = reportId.ToString(),
            ["status"] = "Resolved",
            ["legalHold"] = "false",
            ["resolutionNotes"] = "Evidence quarantined; releasing hold for thread dissolution."
        });
        AssertRedirect(releaseHold, "/Reports?filter=pending");

        var dissolveResp = await PostForm("/Threads/Dissolve", new Dictionary<string, string>
        {
            ["id"] = group.Id.ToString()
        });
        AssertRedirect(dissolveResp, "/Threads");

        int evidenceId;
        string quarantinedPhysicalPath;
        using (var scope = Server!.Services.CreateScope())
        {
            var cleanupJob = scope.ServiceProvider.GetRequiredService<OrphanChatStorageCleanupJob>();
            await cleanupJob.ExecuteAsync();

            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var savedReport = await db.Reports.AsNoTracking().Include(r => r.EvidenceHolds).SingleAsync(r => r.Id == reportId);
            Assert.IsNull(savedReport.TargetId, "TargetId should be SetNull after target account deletion.");
            Assert.AreEqual(bob.UserId, savedReport.TargetUserIdSnapshot);
            Assert.IsFalse(string.IsNullOrWhiteSpace(savedReport.TargetOidcSubHashSnapshot));
            Assert.IsFalse(savedReport.LegalHold);
            Assert.AreEqual(1, savedReport.EvidenceHolds.Count());

            var hold = savedReport.EvidenceHolds.Single();
            evidenceId = hold.Id;
            var storage = scope.ServiceProvider.GetRequiredService<StorageService>();
            quarantinedPhysicalPath = storage.GetFilePhysicalPath(hold.QuarantinedPath, isVault: true);
            Assert.IsTrue(File.Exists(quarantinedPhysicalPath), "Legal-hold file must survive thread dissolution and cleanup job.");
        }

        // Moderator can download evidence; regular user (Alice) is forbidden
        var modDownload = await Http.GetAsync($"/Reports/DownloadEvidence?evidenceId={evidenceId}");
        modDownload.EnsureSuccessStatusCode();
        var aliceDownload = await alice.Client.GetAsync($"/Reports/DownloadEvidence?evidenceId={evidenceId}");
        Assert.AreEqual(HttpStatusCode.Found, aliceDownload.StatusCode);
    }

    [TestMethod]
    public async Task BannedUserAndOidcSubjectCannotRespawnAfterAccountDeletion()
    {
        using var offender = await CreateUserSessionAsync("banoidc");
        const string provider = "OpenIdConnect";
        const string providerKey = "oidc-sub-offender-42";

        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var moderation = scope.ServiceProvider.GetRequiredService<ModerationService>();
            var user = await userManager.FindByIdAsync(offender.UserId);
            Assert.IsNotNull(user);
            await userManager.AddLoginAsync(user, new UserLoginInfo(provider, providerKey, provider));

            // Ban user -> sets User.IsBanned AND records salted hash in BannedOidcSubjects
            await moderation.BanUserAsync(user, "Abuse", "Severe harassment");
        }

        // Active cookie must be rejected immediately on next API call
        var meAfterBan = await offender.Client.GetAsync("/api/session/me");
        Assert.AreEqual(HttpStatusCode.Unauthorized, meAfterBan.StatusCode);

        // Even if the local User row is subsequently deleted, OIDC sign-in MUST be blocked on Line 1 (no 3-second respawn)
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var moderation = scope.ServiceProvider.GetRequiredService<ModerationService>();
            var synchronizer = scope.ServiceProvider.GetRequiredService<OidcAccountSynchronizer>();
            var user = await userManager.FindByIdAsync(offender.UserId);
            Assert.IsNotNull(user);
            await moderation.PurgeUserPiiAndDeleteAsync(user);

            var respawnResult = await synchronizer.SynchronizeAsync(new OidcUserProfile(
                LoginProvider: provider,
                ProviderKey: providerKey,
                UserName: "offender-respawn",
                DisplayName: "Offender Respawn",
                Email: "offender-new@aiursoft.com",
                Roles: new HashSet<string>()));
            Assert.IsFalse(respawnResult.Succeeded);
            Assert.IsTrue(respawnResult.Errors.Any(e => e.Code == "AccountBanned"));

            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            Assert.IsFalse(await db.Users.AnyAsync(u => u.Email == "offender-new@aiursoft.com"));
        }
    }

    [TestMethod]
    public async Task KickedMemberCannotRejoinPublicGroupOrReplaySoftInviteUntilAdminReinvites()
    {
        using var owner = await CreateUserSessionAsync("kickown");
        using var bob = await CreateUserSessionAsync("kickbob");

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await owner.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Kick Enforcement Room",
                AllowDirectJoinWithoutInvitation = true,
                AllowMemberSoftInvitation = true
            }));
        Assert.AreEqual(Code.ResultShown, group.Code);

        // Create a soft invite for Bob before joining, then Bob joins via public /join
        var oldInvite = await ReadProtocolAsync<CreateSoftInviteResponse>(
            await owner.Client.PostAsJsonAsync($"/api/threads/{group.Id}/soft-invite", new CreateSoftInviteRequest
            {
                InvitedUserId = bob.UserId
            }));
        Assert.AreEqual(Code.JobDone, oldInvite.Code);

        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(await bob.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);

        // Kick Bob
        var kickResp = await ReadProtocolAsync<AiurResponse>(await owner.Client.DeleteAsync($"/api/threads/{group.Id}/members/{bob.UserId}"));
        Assert.AreEqual(Code.JobDone, kickResp.Code);

        // Bob cannot rejoin public group via /join
        var rejoinAttempt = await ReadProtocolAsync<AiurResponse>(await bob.Client.PostAsync($"/api/threads/{group.Id}/join", null));
        Assert.AreEqual(Code.Unauthorized, rejoinAttempt.Code);

        // Bob cannot replay old 5-day soft-invite token
        var replayAttempt = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest { Token = oldInvite.Token }));
        Assert.AreEqual(Code.Unauthorized, replayAttempt.Code);

        // Owner explicitly re-invites Bob -> lifts ban and allows Bob back in
        var freshInvite = await ReadProtocolAsync<CreateSoftInviteResponse>(
            await owner.Client.PostAsJsonAsync($"/api/threads/{group.Id}/soft-invite", new CreateSoftInviteRequest
            {
                InvitedUserId = bob.UserId
            }));
        Assert.AreEqual(Code.JobDone, freshInvite.Code);

        var rejoinViaFreshInvite = await ReadProtocolAsync<ThreadDetailResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest { Token = freshInvite.Token }));
        Assert.AreEqual(Code.ResultShown, rejoinViaFreshInvite.Code);
    }

    [TestMethod]
    public async Task BlockingRemovesBilateralContactsAndHidesOnlinePresence()
    {
        using var alice = await CreateUserSessionAsync("blkali");
        using var bob = await CreateUserSessionAsync("blkbob");

        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/contacts/{bob.UserId}", null))).Code);
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(await bob.Client.PostAsync($"/api/contacts/{alice.UserId}", null))).Code);

        var dm = await ReadProtocolAsync<ThreadDetailResponse>(await alice.Client.PostAsync($"/api/threads/direct/{bob.UserId}", null));
        Assert.AreEqual(Code.ResultShown, dm.Code);

        // Alice connects WebSocket so she is visibly online
        using var aliceWs = new ClientWebSocket();
        aliceWs.Options.SetRequestHeader("Cookie", alice.Cookies.GetCookieHeader(Http.BaseAddress!));
        await aliceWs.ConnectAsync(BuildWsUri(), CancellationToken.None);

        // Before blocking, Bob sees Alice online
        var beforeBlock = await ReadProtocolAsync<ThreadDetailResponse>(await bob.Client.GetAsync($"/api/threads/{dm.Id}"));
        Assert.IsTrue(beforeBlock.PeerUser?.IsOnline == true);

        // Alice blocks Bob
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/blocks/{bob.UserId}", null))).Code);

        // Bob's contact list must no longer contain Alice, and DM details/mine must report Alice offline
        var bobContacts = await ReadProtocolAsync<AiurCollection<ContactView>>(await bob.Client.GetAsync("/api/contacts"));
        Assert.IsFalse((bobContacts.Items ?? []).Any(c => c.User.Id == alice.UserId));

        var afterBlockDetails = await ReadProtocolAsync<ThreadDetailResponse>(await bob.Client.GetAsync($"/api/threads/{dm.Id}"));
        Assert.IsFalse(afterBlockDetails.PeerUser?.IsOnline == true);

        var afterBlockMine = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(await bob.Client.GetAsync("/api/threads"));
        var dmRow = (afterBlockMine.Items ?? []).Single(t => t.Id == dm.Id);
        Assert.IsFalse(dmRow.PeerUser?.IsOnline == true);

        await aliceWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [TestMethod]
    public async Task ChangeAvatarIdorAndForward10TimesAndReadIndexClampAndPreviewDerivation()
    {
        using var alice = await CreateUserSessionAsync("sec1ali");
        using var bob = await CreateUserSessionAsync("sec1bob");

        // 1. Upload Alice's avatar, then verify Bob cannot IDOR-bind Alice's avatar via /Manage/ChangeAvatar
        var aliceAvatarGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync("/api/storage/avatar/upload-token", null));
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(CreatePngBytes()), "file", "alice.png");
            var upResp = await alice.Client.PostAsync(aliceAvatarGrant.UploadUrl, form);
            upResp.EnsureSuccessStatusCode();
            var uploaded = JsonConvert.DeserializeObject<FilesUploadResult>(await upResp.Content.ReadAsStringAsync())!;

            var bobAvatarPage = await bob.Client.GetAsync("/Manage/ChangeAvatar");
            var bobHtml = await bobAvatarPage.Content.ReadAsStringAsync();
            var csrf = Regex.Match(bobHtml, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />").Groups[1].Value;
            var idorResp = await bob.Client.PostAsync("/Manage/ChangeAvatar", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["AvatarUrl"] = uploaded.Path,
                ["__RequestVerificationToken"] = csrf
            }));
            // Must NOT redirect (must return view with validation error)
            Assert.AreEqual(HttpStatusCode.OK, idorResp.StatusCode);

            using var scope = Server!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var bobEntity = await db.Users.AsNoTracking().SingleAsync(u => u.Id == bob.UserId);
            Assert.AreNotEqual(uploaded.Path, bobEntity.AvatarRelativePath);
        }

        // 2. Forward attachment 10 times sequentially without hitting ENAMETOOLONG
        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Forward Loop" }));
        var attachGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await alice.Client.PostAsync($"/api/storage/threads/{group.Id}/upload-token?kind=image", null));
        string currentPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(CreatePngBytes()), "file", "long_sample_attachment_filename_for_forwarding.png");
            var upResp = await alice.Client.PostAsync(attachGrant.UploadUrl, form);
            upResp.EnsureSuccessStatusCode();
            currentPath = JsonConvert.DeserializeObject<FilesUploadResult>(await upResp.Content.ReadAsStringAsync())!.Path;
        }

        for (var i = 0; i < 10; i++)
        {
            var copyResp = await ReadProtocolAsync<CopyChatAttachmentResponse>(
                await alice.Client.PostAsJsonAsync($"/api/storage/threads/{group.Id}/copy-from", new CopyChatAttachmentRequest
                {
                    SourceThreadId = group.Id,
                    SourcePath = currentPath
                }));
            Assert.AreEqual(Code.JobDone, copyResp.Code, $"Forward iteration {i} failed: {copyResp.Message}");
            currentPath = copyResp.Path;
            Assert.IsLessThan(200, Path.GetFileName(currentPath).Length);
        }

        // 3. Server-side Preview derivation ignores spoofed client Preview on JSON v2 envelope
        var spoofedSend = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput
                    {
                        Content = "{\"version\":2,\"preview\":\"SPOOFED PHISHING\",\"segments\":[{\"type\":\"text\",\"content\":\"Genuine safe text\"}]}",
                        Preview = "SPOOFED PHISHING"
                    }
                ]
            }));
        Assert.AreEqual(Code.JobDone, spoofedSend.Code);
        Assert.AreEqual("Genuine safe text", spoofedSend.Messages[0].Preview);

        // 4. UpdateMyState clamps ReadMessageIndex=int.MaxValue to current totalCount so future messages still show unread
        var bobJoin = await ReadProtocolAsync<AiurResponse>(
            await ownerAllowJoinAndJoinAsync(alice, bob, group.Id));
        Assert.AreEqual(Code.JobDone, bobJoin.Code);

        var maxReadResp = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PutAsJsonAsync($"/api/threads/{group.Id}/me", new UpdateMyThreadStateRequest
            {
                ReadMessageIndex = int.MaxValue
            }));
        Assert.AreEqual(Code.JobDone, maxReadResp.Code);

        await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
        {
            Commits = [new PushMessageCommitInput { Content = "New message after max read" }]
        });

        var bobDetails = await ReadProtocolAsync<ThreadDetailResponse>(await bob.Client.GetAsync($"/api/threads/{group.Id}"));
        Assert.AreEqual(1, bobDetails.UnreadCount, "Clamped ReadMessageIndex must allow subsequent messages to increment unreadCount.");
    }

    [TestMethod]
    public async Task LegalHoldBlocksDissolveAndPreservesStorageOnLastMemberLeave()
    {
        using var alice = await CreateUserSessionAsync("lh_owner");
        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "LegalHold Thread" }));

        var sendResp = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Evidence message under legal hold" }]
            }));
        Assert.AreEqual(Code.JobDone, sendResp.Code);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            db.Reports.Add(new Report
            {
                TriggerId = alice.UserId,
                TriggerUserIdSnapshot = alice.UserId,
                TargetId = alice.UserId,
                TargetUserIdSnapshot = alice.UserId,
                TargetThreadId = group.Id,
                Reason = "Active legal hold on thread",
                LegalHold = true
            });
            await db.SaveChangesAsync();
        }

        // 1. Group owner cannot dissolve a thread under LegalHold
        var dissolveResp = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.DeleteAsync($"/api/threads/{group.Id}"));
        Assert.AreEqual(Code.Conflict, dissolveResp.Code);

        // 2. Last member leaving a thread under LegalHold leaves membership cleanly while preserving thread & ArrayDb messages
        var leaveResp = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PostAsync($"/api/threads/{group.Id}/leave", null));
        Assert.AreEqual(Code.JobDone, leaveResp.Code);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<MessageStorageService>();
            Assert.IsNotNull(await db.ChatThreads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == group.Id),
                "Thread row under LegalHold must not be deleted when last member leaves.");
            Assert.AreEqual(1, storage.GetCount(group.Id),
                "ArrayDb messages under LegalHold must remain intact when last member leaves.");
        }
    }

    [TestMethod]
    public async Task DeletedUserCookieIsImmediatelyRejectedAndSessionMeReturnsFreshCsrfToken()
    {
        using var victim = await CreateUserSessionAsync("delcookie");

        // 1. Active session returns fresh csrfToken in /api/session/me
        var meResp = await victim.Client.GetAsync("/api/session/me");
        meResp.EnsureSuccessStatusCode();
        var meJson = JsonConvert.DeserializeAnonymousType(await meResp.Content.ReadAsStringAsync(), new { id = "", csrfToken = "" })!;
        Assert.AreEqual(victim.UserId, meJson.id);
        Assert.IsFalse(string.IsNullOrWhiteSpace(meJson.csrfToken), "/api/session/me must return a fresh csrfToken.");

        // 2. Admin deletes the user while the user still holds their existing auth cookie
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var moderation = scope.ServiceProvider.GetRequiredService<ModerationService>();
            var user = await userManager.FindByIdAsync(victim.UserId);
            Assert.IsNotNull(user);
            await moderation.PurgeUserPiiAndDeleteAsync(user);
        }

        // 3. Subsequent request with the old cookie MUST be rejected immediately (401), never surviving 30 minutes
        var afterDelete = await victim.Client.GetAsync("/api/session/me");
        Assert.AreEqual(HttpStatusCode.Unauthorized, afterDelete.StatusCode);
    }

    private static async Task<HttpResponseMessage> ownerAllowJoinAndJoinAsync(UserSession owner, UserSession member, int threadId)
    {
        var update = await owner.Client.PutAsJsonAsync($"/api/threads/{threadId}", new UpdateThreadRequest
        {
            AllowDirectJoinWithoutInvitation = true
        });
        update.EnsureSuccessStatusCode();
        return await member.Client.PostAsync($"/api/threads/{threadId}/join", null);
    }
}

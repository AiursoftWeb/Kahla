using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.BackgroundJobs;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.OfficialPlugins;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using static Aiursoft.WebTools.Extends;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaWave2LandingAndLegalTests : TestBase
{
    protected override async Task<IHost> CreateHostAsync(string[] arguments, int port) =>
        await AppAsync<Startup>(["--applicationName", typeof(Startup).Assembly.GetName().Name!, ..arguments], port: port);
    [TestMethod]
    public async Task AnonymousLegalTrioAndLandingPageAreAccessibleWithoutLogin()
    {
        var home = await Http.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, home.StatusCode);
        AssertStrictPublicCsp(home);
        var homeHtml = await home.Content.ReadAsStringAsync();
        StringAssert.Contains(homeHtml, "landing-sign-in-btn");
        StringAssert.Contains(homeHtml, "/terms");
        StringAssert.Contains(homeHtml, "/aup");
        StringAssert.Contains(homeHtml, "/privacy");
        StringAssert.Contains(homeHtml, "abuse@aiursoft.com");
        Assert.DoesNotContain("leadership@aiursoft.com", homeHtml);
        StringAssert.Contains(homeHtml, "<!--email_off-->");
        StringAssert.Contains(homeHtml, "<!--/email_off-->");
        StringAssert.Contains(homeHtml, "AIURSOFT LIMITED");

        var terms = await Http.GetAsync("/terms");
        Assert.AreEqual(HttpStatusCode.OK, terms.StatusCode);
        AssertStrictPublicCsp(terms);
        var termsHtml = await terms.Content.ReadAsStringAsync();
        StringAssert.Contains(termsHtml, "Kahla Terms of Service");
        StringAssert.Contains(termsHtml, "AIURSOFT LIMITED");
        StringAssert.Contains(termsHtml, "18 years old");
        StringAssert.Contains(termsHtml, "20 MB");
        StringAssert.Contains(termsHtml, "120 days");
        StringAssert.Contains(termsHtml, "legal@aiursoft.com");
        StringAssert.Contains(termsHtml, "abuse@aiursoft.com");
        Assert.DoesNotContain("leadership@aiursoft.com", termsHtml);
        StringAssert.Contains(termsHtml, "<!--email_off-->");
        StringAssert.Contains(termsHtml, "<!--/email_off-->");

        var aup = await Http.GetAsync("/aup");
        Assert.AreEqual(HttpStatusCode.OK, aup.StatusCode);
        AssertStrictPublicCsp(aup);
        var aupHtml = await aup.Content.ReadAsStringAsync();
        StringAssert.Contains(aupHtml, "Kahla Acceptable Use Policy");
        StringAssert.Contains(aupHtml, "CSAM");
        StringAssert.Contains(aupHtml, "180 days");
        StringAssert.Contains(aupHtml, "abuse@aiursoft.com");
        Assert.DoesNotContain("leadership@aiursoft.com", aupHtml);
        StringAssert.Contains(aupHtml, "<!--email_off-->");
        StringAssert.Contains(aupHtml, "<!--/email_off-->");

        var privacy = await Http.GetAsync("/privacy");
        Assert.AreEqual(HttpStatusCode.OK, privacy.StatusCode);
        AssertStrictPublicCsp(privacy);
        var privacyHtml = await privacy.Content.ReadAsStringAsync();
        StringAssert.Contains(privacyHtml, "Kahla Privacy Notice");
        StringAssert.Contains(privacyHtml, "not end-to-end encrypted");
        StringAssert.Contains(privacyHtml, "Deleted User");
        StringAssert.Contains(privacyHtml, "privacy@aiursoft.com");
        StringAssert.Contains(privacyHtml, "mailto:security@aiursoft.com");
        StringAssert.Contains(privacyHtml, "abuse@aiursoft.com");
        Assert.DoesNotContain("leadership@aiursoft.com", privacyHtml);
        StringAssert.Contains(privacyHtml, "<!--email_off-->");
        StringAssert.Contains(privacyHtml, "<!--/email_off-->");

        Assert.AreEqual("mailto:security@aiursoft.com", WebPushSenderService.DefaultSubject);
    }

    private static void AssertStrictPublicCsp(HttpResponseMessage response)
    {
        var csp = string.Join("; ", response.Headers.GetValues("Content-Security-Policy"));
        StringAssert.Contains(csp, "default-src 'self'");
        StringAssert.Contains(csp, "script-src 'self'");
        StringAssert.Contains(csp, "style-src 'self'");
        Assert.DoesNotContain("unsafe-inline", csp, "Public landing and legal pages must not allow unsafe-inline.");
    }

    [TestMethod]
    public async Task LegalTermsAcceptanceValidatesInputAndPersistsTimestampInDatabase()
    {
        var (email, _) = await RegisterAndLoginAsync(acceptLegalTerms: false);

        // 1. Fresh user has not accepted legal terms yet
        var beforeResp = await Http.GetAsync("/api/session/me");
        beforeResp.EnsureSuccessStatusCode();
        using (var doc = JsonDocument.Parse(await beforeResp.Content.ReadAsStringAsync()))
        {
            Assert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("acceptedLegalTermsVersion").ValueKind);
            Assert.AreEqual(User.CurrentLegalTermsVersion, doc.RootElement.GetProperty("requiredLegalTermsVersion").GetString());
        }

        // 2. Reject unchecked confirmation
        var uncheckedResp = await Http.PostAsJsonAsync("/api/session/accept-legal-terms", new AcceptLegalTermsRequest
        {
            Version = User.CurrentLegalTermsVersion,
            ConfirmedAge18AndTerms = false
        });
        var uncheckedBody = JsonConvert.DeserializeObject<AiurResponse>(await uncheckedResp.Content.ReadAsStringAsync())!;
        Assert.AreEqual(Code.InvalidInput, uncheckedBody.Code);

        // 3. Reject stale/unknown version
        var staleResp = await Http.PostAsJsonAsync("/api/session/accept-legal-terms", new AcceptLegalTermsRequest
        {
            Version = "1999-01-01-v0",
            ConfirmedAge18AndTerms = true
        });
        var staleBody = JsonConvert.DeserializeObject<AiurResponse>(await staleResp.Content.ReadAsStringAsync())!;
        Assert.AreEqual(Code.InvalidInput, staleBody.Code);

        // 4. Accept valid 18+ confirmation -> persisted to DB
        var acceptResp = await Http.PostAsJsonAsync("/api/session/accept-legal-terms", new AcceptLegalTermsRequest
        {
            Version = User.CurrentLegalTermsVersion,
            ConfirmedAge18AndTerms = true
        });
        var acceptBody = JsonConvert.DeserializeObject<AiurResponse>(await acceptResp.Content.ReadAsStringAsync())!;
        Assert.AreEqual(Code.JobDone, acceptBody.Code);

        var afterResp = await Http.GetAsync("/api/session/me");
        afterResp.EnsureSuccessStatusCode();
        using (var doc = JsonDocument.Parse(await afterResp.Content.ReadAsStringAsync()))
        {
            Assert.AreEqual(User.CurrentLegalTermsVersion, doc.RootElement.GetProperty("acceptedLegalTermsVersion").GetString());
        }

        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var savedUser = await db.Users.AsNoTracking().SingleAsync(u => u.Email == email);
        Assert.AreEqual(User.CurrentLegalTermsVersion, savedUser.AcceptedLegalTermsVersion);
        Assert.IsNotNull(savedUser.AcceptedLegalTermsAtUtc);
    }

    [TestMethod]
    public async Task AdminDashboardDissolveBlocksThreadUnderActiveLegalHold()
    {
        await LoginAsAdmin();

        var groupResp = await Http.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
        {
            Name = "Admin LegalHold Protected Thread"
        });
        groupResp.EnsureSuccessStatusCode();
        var group = JsonConvert.DeserializeObject<ThreadDetailResponse>(await groupResp.Content.ReadAsStringAsync())!;

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var admin = await db.Users.AsNoTracking().FirstAsync(u => u.Email == "admin@default.com");
            db.Reports.Add(new Report
            {
                TriggerId = admin.Id,
                TriggerUserIdSnapshot = admin.Id,
                TargetId = admin.Id,
                TargetUserIdSnapshot = admin.Id,
                TargetThreadId = group.Id,
                Reason = "Active legal hold blocking admin dissolve",
                LegalHold = true
            });
            await db.SaveChangesAsync();
        }

        var detailsHtml = await Http.GetStringAsync($"/Threads/Details/{group.Id}");
        var tokenMatch = Regex.Match(detailsHtml, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""");
        Assert.IsTrue(tokenMatch.Success, "Missing antiforgery token on /Threads/Details.");

        var dissolveResp = await Http.PostAsync($"/Threads/Dissolve/{group.Id}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, dissolveResp.StatusCode);
        StringAssert.Contains(dissolveResp.Headers.Location?.ToString() ?? string.Empty, $"/Threads/Details/{group.Id}");

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            Assert.IsNotNull(await db.ChatThreads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == group.Id),
                "Admin dissolve must not delete a thread while an active Legal Hold is attached.");
        }
    }

    [TestMethod]
    public async Task UnacceptedUserIsBlockedOnBusinessApisAndWebSocketUntilAccepted()
    {
        var cookies = new CookieContainer();
        using var handler = new HttpClientHandler();
        handler.CookieContainer = cookies;
        handler.AllowAutoRedirect = false;
        using var client = new HttpClient(handler);
        client.BaseAddress = Http.BaseAddress;

        var regPage = await client.GetStringAsync("/Account/Register");
        var tokenMatch = Regex.Match(regPage, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""");
        Assert.IsTrue(tokenMatch.Success);

        var email = $"gate-block-{Guid.NewGuid():N}"[..20] + "@aiursoft.com";
        var register = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = "Test-Password-123",
            ["ConfirmPassword"] = "Test-Password-123",
            ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, register.StatusCode);

        // Allowlisted bootstrap endpoint must still work
        var meResp = await client.GetAsync("/api/session/me");
        Assert.AreEqual(HttpStatusCode.OK, meResp.StatusCode);

        // Business REST endpoints must all return 451 until 18+ legal terms are accepted
        var blockedRequests = new List<HttpResponseMessage>
        {
            await client.GetAsync("/api/threads"),
            await client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Blocked Group" }),
            await client.GetAsync("/api/contacts"),
            await client.GetAsync("/api/session/preferences"),
            await client.PostAsync("/api/storage/avatar/upload-token", null)
        };
        foreach (var resp in blockedRequests)
        {
            Assert.AreEqual(HttpStatusCode.UnavailableForLegalReasons, resp.StatusCode,
                $"Expected 451 for {resp.RequestMessage?.RequestUri}, got {(int)resp.StatusCode}");
            var payload = await resp.Content.ReadAsStringAsync();
            StringAssert.Contains(payload, "LEGAL_TERMS_NOT_ACCEPTED");
            StringAssert.Contains(payload, User.CurrentLegalTermsVersion);
        }

        // WebSocket /api/ws must also be rejected before upgrade
        var wsUri = new Uri($"ws://localhost:{Http.BaseAddress!.Port}/api/ws");
        var cookieHeader = cookies.GetCookieHeader(Http.BaseAddress!);
        using (var blockedWs = new ClientWebSocket())
        {
            blockedWs.Options.SetRequestHeader("Cookie", cookieHeader);
            blockedWs.Options.SetRequestHeader("Origin", $"http://localhost:{Http.BaseAddress!.Port}");
            var rejected = false;
            try
            {
                await blockedWs.ConnectAsync(wsUri, CancellationToken.None);
            }
            catch (WebSocketException)
            {
                rejected = true;
            }
            Assert.IsTrue(rejected, "WebSocket /api/ws must reject unaccepted users before upgrade.");
        }

        // Accept legal terms -> cache invalidates immediately and APIs + WS open cleanly
        await AcceptCurrentLegalTermsAsync(client);

        var threadsResp = await client.GetAsync("/api/threads");
        Assert.AreEqual(HttpStatusCode.OK, threadsResp.StatusCode);

        var createGroupResp = await client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
        {
            Name = "Accepted Group"
        });
        Assert.AreEqual(HttpStatusCode.OK, createGroupResp.StatusCode);

        using var allowedWs = new ClientWebSocket();
        allowedWs.Options.SetRequestHeader("Cookie", cookieHeader);
        allowedWs.Options.SetRequestHeader("Origin", $"http://localhost:{Http.BaseAddress!.Port}");
        await allowedWs.ConnectAsync(wsUri, CancellationToken.None);
        Assert.AreEqual(WebSocketState.Open, allowedWs.State);
        await allowedWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [TestMethod]
    public async Task ExpiredAttachmentCleanupJobPreservesActiveLegalHoldThreadFiles()
    {
        await LoginAsAdmin();

        var heldResp = await Http.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Held Vault Thread" });
        heldResp.EnsureSuccessStatusCode();
        var heldThread = JsonConvert.DeserializeObject<ThreadDetailResponse>(await heldResp.Content.ReadAsStringAsync())!;

        var normalResp = await Http.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Normal Vault Thread" });
        normalResp.EnsureSuccessStatusCode();
        var normalThread = JsonConvert.DeserializeObject<ThreadDetailResponse>(await normalResp.Content.ReadAsStringAsync())!;

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var admin = await db.Users.AsNoTracking().FirstAsync(u => u.Email == "admin@default.com");
            db.Reports.Add(new Report
            {
                TriggerId = admin.Id,
                TriggerUserIdSnapshot = admin.Id,
                TargetId = admin.Id,
                TargetUserIdSnapshot = admin.Id,
                TargetThreadId = heldThread.Id,
                Reason = "Active legal hold protecting 120d+ vault attachments",
                LegalHold = true
            });
            await db.SaveChangesAsync();
        }

        var folders = GetService<FeatureFoldersProvider>();
        var vaultRoot = folders.GetVaultFolder();
        var heldFile = Path.Combine(vaultRoot, "chat", heldThread.Id.ToString(CultureInfo.InvariantCulture), "2020", "01", "01", "evidence.bin");
        var normalFile = Path.Combine(vaultRoot, "chat", normalThread.Id.ToString(CultureInfo.InvariantCulture), "2020", "01", "01", "expired.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(heldFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(normalFile)!);
        await File.WriteAllBytesAsync(heldFile, [1, 2, 3, 4]);
        await File.WriteAllBytesAsync(normalFile, [5, 6, 7, 8]);
        var oldUtc = DateTime.UtcNow.AddDays(-200);
        File.SetLastWriteTimeUtc(heldFile, oldUtc);
        File.SetLastWriteTimeUtc(normalFile, oldUtc);

        using (var scope = Server!.Services.CreateScope())
        {
            var job = scope.ServiceProvider.GetRequiredService<OrphanChatStorageCleanupJob>();
            await job.ExecuteAsync();
        }

        Assert.IsTrue(File.Exists(heldFile), "Expired attachments under an active Legal Hold thread must NOT be purged.");
        Assert.IsFalse(File.Exists(normalFile), "Expired attachments under a normal thread without Legal Hold must be purged.");
    }

    [TestMethod]
    public async Task LandingPageLocalizesInChineseCultureAndAll28ResxAreComplete()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/");
        req.Headers.Add("Accept-Language", "zh-CN");
        var resp = await Http.SendAsync(req);
        Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
        var html = WebUtility.HtmlDecode(await resp.Content.ReadAsStringAsync());
        StringAssert.Contains(html, "登录");
        StringAssert.Contains(html, "创建账号");
        StringAssert.Contains(html, "仅限成年人（18+）");
        StringAssert.Contains(html, "服务条款");
        StringAssert.Contains(html, "可接受使用政策与安全");
        StringAssert.Contains(html, "隐私声明");
        StringAssert.Contains(html, "举报滥用");
        StringAssert.Contains(html, "源代码");

        // Verify all 28 target languages have valid, non-empty keys for Home/Index, MarketingFooter, and ThreadsController
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aiursoft.Kahla.sln")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir);

        var resRoot = Path.Combine(dir.FullName, "src", "Aiursoft.Kahla", "Resources");
        var cultures = LocalizationPlugin.SupportedCultures.Keys
            .Where(c => !string.Equals(c, "en-US", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.HasCount(28, cultures);

        var checks = new (string PathTpl, string[] RequiredKeys)[]
        {
            (
                Path.Combine(resRoot, "Views", "Home", "Index.{0}.resx"),
                [
                    "Aiursoft Kahla",
                    "Fast, reliable cross-platform messaging by Aiursoft.",
                    "Sign in",
                    "Create an account",
                    "Adults only (18+). Operated by AIURSOFT LIMITED.",
                    "Legal and support links",
                    "Terms of Service",
                    "Acceptable Use & Safety",
                    "Privacy Notice",
                    "Report Abuse",
                    "Source Code",
                    "Language"
                ]
            ),
            (
                Path.Combine(resRoot, "Views", "Shared", "Components", "MarketingFooter", "Default.{0}.resx"),
                [
                    "Aiursoft Kahla - Fast, reliable cross-platform messaging.",
                    "Terms of Service",
                    "Acceptable Use & Safety",
                    "Privacy Notice",
                    "Report Abuse",
                    "Source Code"
                ]
            ),
            (
                Path.Combine(resRoot, "Controllers", "ThreadsController.{0}.resx"),
                [
                    "Cannot dissolve this thread while an active Legal Hold is attached. Quarantine evidence and release the Legal Hold on the Reports page first."
                ]
            )
        };

        foreach (var culture in cultures)
        {
            foreach (var (pathTpl, requiredKeys) in checks)
            {
                var path = string.Format(CultureInfo.InvariantCulture, pathTpl, culture);
                Assert.IsTrue(File.Exists(path), $"Missing resx file: {path}");
                var doc = XDocument.Load(path);
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var node in doc.Root!.Elements("data"))
                {
                    var key = node.Attribute("name")?.Value ?? string.Empty;
                    var val = node.Element("value")?.Value ?? string.Empty;
                    Assert.IsFalse(string.IsNullOrWhiteSpace(key), $"Empty key in {path}");
                    Assert.IsFalse(string.IsNullOrWhiteSpace(val), $"Empty value for '{key}' in {path}");
                    Assert.IsTrue(map.TryAdd(key, val), $"Duplicate key '{key}' in {path}");
                }

                foreach (var reqKey in requiredKeys)
                {
                    Assert.IsTrue(map.ContainsKey(reqKey), $"Missing required key '{reqKey}' in {path}");
                }
            }
        }
    }
}

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaWave2LandingAndLegalTests : TestBase
{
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
        StringAssert.Contains(homeHtml, "leadership@aiursoft.com");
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
        StringAssert.Contains(termsHtml, "leadership@aiursoft.com");

        var aup = await Http.GetAsync("/aup");
        Assert.AreEqual(HttpStatusCode.OK, aup.StatusCode);
        AssertStrictPublicCsp(aup);
        var aupHtml = await aup.Content.ReadAsStringAsync();
        StringAssert.Contains(aupHtml, "Kahla Acceptable Use Policy");
        StringAssert.Contains(aupHtml, "CSAM");
        StringAssert.Contains(aupHtml, "180 days");
        StringAssert.Contains(aupHtml, "leadership@aiursoft.com");

        var privacy = await Http.GetAsync("/privacy");
        Assert.AreEqual(HttpStatusCode.OK, privacy.StatusCode);
        AssertStrictPublicCsp(privacy);
        var privacyHtml = await privacy.Content.ReadAsStringAsync();
        StringAssert.Contains(privacyHtml, "Kahla Privacy Notice");
        StringAssert.Contains(privacyHtml, "not end-to-end encrypted");
        StringAssert.Contains(privacyHtml, "Deleted User");
        StringAssert.Contains(privacyHtml, "leadership@aiursoft.com");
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
        var (email, _) = await RegisterAndLoginAsync();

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
}

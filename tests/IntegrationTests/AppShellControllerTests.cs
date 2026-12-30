using System.Net;
using System.Text.Json;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class AppShellControllerTests : TestBase
{
    [TestMethod]
    public async Task AnonymousRootShowsLandingPageAndAppRedirectsToLogin()
    {
        var rootResponse = await Http.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, rootResponse.StatusCode);
        var rootHtml = await rootResponse.Content.ReadAsStringAsync();
        Assert.Contains("/Account/Login", rootHtml);
        Assert.Contains("/terms", rootHtml);
        Assert.Contains("/aup", rootHtml);
        Assert.Contains("/privacy", rootHtml);
        Assert.Contains("leadership@aiursoft.com", rootHtml);
        Assert.Contains("AIURSOFT LIMITED", rootHtml);

        var appResponse = await Http.GetAsync("/app");
        AssertRedirect(appResponse, "/Account/Login?ReturnUrl=%2Fapp");

        var apiResponse = await Http.GetAsync("/api/session/me");
        Assert.AreEqual(HttpStatusCode.Unauthorized, apiResponse.StatusCode);
    }

    [TestMethod]
    public async Task RegularUserGetsAppShellWithoutAdminFlag()
    {
        var (email, _) = await RegisterAndLoginAsync();

        var rootResponse = await Http.GetAsync("/");
        AssertRedirect(rootResponse, "/app");

        var appResponse = await Http.GetAsync("/app");
        appResponse.EnsureSuccessStatusCode();
        var appHtml = await appResponse.Content.ReadAsStringAsync();
        Assert.Contains("kahla-root", appHtml);
        Assert.Contains("<base href=\"/app\"", appHtml);
        Assert.Contains("type=\"module\"", appHtml);

        var sessionResponse = await Http.GetAsync("/api/session/me");
        sessionResponse.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await sessionResponse.Content.ReadAsStringAsync());
        Assert.AreEqual(email, doc.RootElement.GetProperty("email").GetString());
        Assert.IsFalse(doc.RootElement.GetProperty("canAccessAdmin").GetBoolean());
    }

    [TestMethod]
    public async Task AdminUserGetsCanAccessAdminTrue()
    {
        await LoginAsAdmin();

        var rootResponse = await Http.GetAsync("/");
        AssertRedirect(rootResponse, "/app");

        var sessionResponse = await Http.GetAsync("/api/session/me");
        sessionResponse.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await sessionResponse.Content.ReadAsStringAsync());
        Assert.AreEqual("admin@default.com", doc.RootElement.GetProperty("email").GetString());
        Assert.IsTrue(doc.RootElement.GetProperty("canAccessAdmin").GetBoolean());
    }
}

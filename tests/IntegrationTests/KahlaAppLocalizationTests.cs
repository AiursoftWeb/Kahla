using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Aiursoft.WebTools.Extends;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaAppLocalizationTests : TestBase
{
    protected override async Task<IHost> CreateHostAsync(string[] arguments, int port) =>
        await AppAsync<Startup>(["--applicationName", typeof(Startup).Assembly.GetName().Name!, ..arguments], port: port);

    [TestMethod]
    public async Task AppIndexHtmlRedirectsToAppAndDefaultCultureExposes29Languages()
    {
        await RegisterAndLoginAsync();

        var legacyRedirect = await Http.GetAsync("/app/index.html");
        AssertRedirect(legacyRedirect, "/app");

        var appResponse = await Http.GetAsync("/app");
        Assert.AreEqual(HttpStatusCode.OK, appResponse.StatusCode);
        Assert.AreEqual("no-cache", string.Join(", ", appResponse.Headers.GetValues("Cache-Control")));
        var varyHeader = string.Join(", ", appResponse.Headers.GetValues("Vary"));
        StringAssert.Contains(varyHeader, "Cookie");
        StringAssert.Contains(varyHeader, "Accept-Language");

        var html = await appResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "lang=\"en-US\"");
        StringAssert.Contains(html, "id=\"loc-data\"");
        StringAssert.Contains(html, "data-culture=\"en-US\"");
        StringAssert.Contains(html, "data-key=\"settings.title\">Advanced Settings</span>");
        StringAssert.Contains(html, "data-key=\"common.membersCount\">{0} members</span>");
        StringAssert.Contains(html, "src=\"/app/theme-init.js\"");
        StringAssert.Contains(html, "type=\"module\"");

        var themeInitResponse = await Http.GetAsync("/app/theme-init.js");
        Assert.AreEqual(HttpStatusCode.OK, themeInitResponse.StatusCode);
        Assert.AreEqual("text/javascript", themeInitResponse.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("no-cache", string.Join(", ", themeInitResponse.Headers.GetValues("Cache-Control")));

        var sessionResponse = await Http.GetAsync("/api/session/me");
        sessionResponse.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await sessionResponse.Content.ReadAsStringAsync());
        Assert.AreEqual("en-US", doc.RootElement.GetProperty("culture").GetString());
        var cultures = doc.RootElement.GetProperty("supportedCultures")
            .EnumerateArray()
            .Select(x => x.GetProperty("code").GetString()!)
            .ToList();
        Assert.HasCount(29, cultures);
        Assert.IsTrue(cultures.Contains("en-US"));
        Assert.IsTrue(cultures.Contains("zh-CN"));
        Assert.IsTrue(cultures.Contains("hr-HR"));
    }

    [TestMethod]
    public async Task CultureSetSwitchesAppShellLocDataToChineseAndPreservesPlaceholders()
    {
        await RegisterAndLoginAsync();

        var setCulture = await Http.GetAsync("/Culture/Set?culture=zh-CN&returnUrl=%2Fapp%23%2Fsettings");
        AssertRedirect(setCulture, "/app#/settings");
        Assert.IsTrue(
            setCulture.Headers.TryGetValues("Set-Cookie", out var setCookies) &&
            setCookies.Any(c => c.Contains(".AspNetCore.Culture", StringComparison.OrdinalIgnoreCase)));

        var appResponse = await Http.GetAsync("/app");
        Assert.AreEqual(HttpStatusCode.OK, appResponse.StatusCode);
        var html = await appResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "lang=\"zh-CN\"");
        StringAssert.Contains(html, "data-culture=\"zh-CN\"");

        var settingsTitleMatch = Regex.Match(html, "data-key=\"settings\\.title\">([^<]+)</span>");
        Assert.IsTrue(settingsTitleMatch.Success, "Missing settings.title span in #loc-data.");
        var settingsTitle = WebUtility.HtmlDecode(settingsTitleMatch.Groups[1].Value);
        Assert.AreNotEqual("Advanced Settings", settingsTitle, "Expected zh-CN translation for settings.title.");
        Assert.IsTrue(Regex.IsMatch(settingsTitle, @"[\u4e00-\u9fff]"), $"Expected CJK text in settings.title, got: {settingsTitle}");

        var placeholderMatch = Regex.Match(html, "data-key=\"common\\.membersCount\">([^<]+)</span>");
        Assert.IsTrue(placeholderMatch.Success, "Missing common.membersCount span in #loc-data.");
        var membersLabel = WebUtility.HtmlDecode(placeholderMatch.Groups[1].Value);
        StringAssert.Contains(membersLabel, "{0}");
        Assert.IsTrue(Regex.IsMatch(membersLabel, @"[\u4e00-\u9fff]"), $"Expected CJK text in common.membersCount, got: {membersLabel}");

        var sessionResponse = await Http.GetAsync("/api/session/me");
        sessionResponse.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await sessionResponse.Content.ReadAsStringAsync());
        Assert.AreEqual("zh-CN", doc.RootElement.GetProperty("culture").GetString());
    }
}

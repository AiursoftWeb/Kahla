using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Aiursoft.WebTools.OfficialPlugins;
using static Aiursoft.WebTools.Extends;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public partial class KahlaAppLocalizationTests : TestBase
{
    [GeneratedRegex(@"@?Localizer\[""((?:\\.|[^""\\])*)""\]")]
    private static partial Regex LocalizerKeyRegex();

    [GeneratedRegex(@"\{\d+(?:[,\-]\d+)?(?::[^{}]*)?\}")]
    private static partial Regex CompositePlaceholderRegex();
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
        StringAssert.Contains(html, "dir=\"ltr\"");
        StringAssert.Contains(html, "id=\"loc-data\"");
        StringAssert.Contains(html, "data-culture=\"en-US\"");
        StringAssert.Contains(html, "data-key=\"settings.title\">Advanced Settings</span>");
        StringAssert.Contains(html, "data-key=\"common.membersCount\">{0} members</span>");
        StringAssert.Contains(html, "data-key=\"invite.openGroup\">Go to Group</span>");
        StringAssert.Contains(html, "data-key=\"welcome.titleAnonymous\">Welcome back.</span>");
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

        var setCulture = await Http.PostAsync("/Culture/Set", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["culture"] = "zh-CN",
            ["returnUrl"] = "/app#/settings"
        }));
        AssertRedirect(setCulture, "/app#/settings");
        Assert.IsTrue(
            setCulture.Headers.TryGetValues("Set-Cookie", out var setCookies) &&
            setCookies.Any(c => c.Contains(".AspNetCore.Culture", StringComparison.OrdinalIgnoreCase)));

        var appResponse = await Http.GetAsync("/app");
        Assert.AreEqual(HttpStatusCode.OK, appResponse.StatusCode);
        var html = await appResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "lang=\"zh-CN\"");
        StringAssert.Contains(html, "dir=\"ltr\"");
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

    [TestMethod]
    public async Task All28TargetLanguagesHaveValidCompleteAppResourcesAndRenderLocalizedShell()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aiursoft.Kahla.sln")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Could not locate repository root containing Aiursoft.Kahla.sln.");

        var viewPath = Path.Combine(dir.FullName, "src", "Aiursoft.Kahla", "Views", "App", "Index.cshtml");
        var resxDir = Path.Combine(dir.FullName, "src", "Aiursoft.Kahla", "Resources", "Views", "App");
        var viewText = await File.ReadAllTextAsync(viewPath);

        var expectedKeys = new List<string>();
        var seenExpected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in LocalizerKeyRegex().Matches(viewText))
        {
            var key = match.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
            if (seenExpected.Add(key))
            {
                expectedKeys.Add(key);
            }
        }
        Assert.IsNotEmpty(expectedKeys);

        var targetCultures = LocalizationPlugin.SupportedCultures
            .Where(c => !string.Equals(c.Key, "en-US", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Key)
            .ToList();
        Assert.HasCount(28, targetCultures);

        foreach (var culture in targetCultures)
        {
            var resxPath = Path.Combine(resxDir, $"Index.{culture}.resx");
            Assert.IsTrue(File.Exists(resxPath), $"Missing app resource file for culture '{culture}': {resxPath}");

            var doc = XDocument.Load(resxPath);
            var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dataNode in doc.Root!.Elements("data"))
            {
                var key = dataNode.Attribute("name")?.Value ?? string.Empty;
                var value = dataNode.Element("value")?.Value ?? string.Empty;
                Assert.IsFalse(string.IsNullOrWhiteSpace(key), $"Empty key in {resxPath}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(value), $"Empty value for '{key}' in {resxPath}");
                Assert.IsTrue(entries.TryAdd(key, value), $"Duplicate case-insensitive key '{key}' in {resxPath}");

                var keyPlaceholders = CompositePlaceholderRegex().Matches(key).Select(m => m.Value).Order(StringComparer.Ordinal).ToList();
                var valuePlaceholders = CompositePlaceholderRegex().Matches(value).Select(m => m.Value).Order(StringComparer.Ordinal).ToList();
                CollectionAssert.AreEqual(keyPlaceholders, valuePlaceholders, $"Placeholder mismatch for '{key}' in {resxPath}");
            }

            foreach (var expectedKey in expectedKeys)
            {
                Assert.IsTrue(entries.ContainsKey(expectedKey), $"Missing key '{expectedKey}' in {resxPath}");
            }
        }

        await RegisterAndLoginAsync();

        foreach (var (culture, expectedDir, expectedPattern) in new[]
                 {
                     ("ja-JP", "ltr", @"[\u3040-\u30ff\u4e00-\u9fff]"),
                     ("ar-SA", "rtl", @"[\u0600-\u06ff]")
                 })
        {
            var setCulture = await Http.PostAsync("/Culture/Set", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["culture"] = culture,
                ["returnUrl"] = "/app#/settings"
            }));
            AssertRedirect(setCulture, "/app#/settings");

            var appResponse = await Http.GetAsync("/app");
            Assert.AreEqual(HttpStatusCode.OK, appResponse.StatusCode);
            var html = await appResponse.Content.ReadAsStringAsync();
            StringAssert.Contains(html, $"lang=\"{culture}\"");
            StringAssert.Contains(html, $"dir=\"{expectedDir}\"");
            StringAssert.Contains(html, $"data-culture=\"{culture}\"");

            var settingsTitleMatch = Regex.Match(html, "data-key=\"settings\\.title\">([^<]+)</span>");
            Assert.IsTrue(settingsTitleMatch.Success, $"Missing settings.title span for {culture}.");
            var settingsTitle = WebUtility.HtmlDecode(settingsTitleMatch.Groups[1].Value);
            Assert.IsTrue(Regex.IsMatch(settingsTitle, expectedPattern), $"Expected localized settings.title for {culture}, got: {settingsTitle}");

            var placeholderMatch = Regex.Match(html, "data-key=\"common\\.membersCount\">([^<]+)</span>");
            Assert.IsTrue(placeholderMatch.Success, $"Missing common.membersCount span for {culture}.");
            var membersLabel = WebUtility.HtmlDecode(placeholderMatch.Groups[1].Value);
            StringAssert.Contains(membersLabel, "{0}");
            Assert.IsTrue(Regex.IsMatch(membersLabel, expectedPattern), $"Expected localized common.membersCount for {culture}, got: {membersLabel}");
        }
    }
}

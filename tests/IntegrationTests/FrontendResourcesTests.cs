using System.Text.RegularExpressions;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public partial class FrontendResourcesTests : TestBase
{
    [GeneratedRegex(@"<script\b(?![^>]*\bsrc\s*=)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InlineScriptTagRegex();

    [GeneratedRegex(@"\bon(?:click|change|submit|input|load|error|focus|blur|keyup|keydown|mouseover|mouseout)\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex InlineEventHandlerRegex();

    [TestMethod]
    [DataRow("css/app.css", "text/css")]
    [DataRow("js/app.js", "text/javascript")]
    [DataRow("fonts/poppins-latin-400-normal.woff2", "font/woff2")]
    [DataRow("img/flags/cn.png", "image/png")]
    public async Task ServesApplicationUiStackAssets(string path, string contentType)
    {
        var response = await Http.GetAsync($"/node_modules/@aiursoft/uistack/dist/{path}");
        response.EnsureSuccessStatusCode();
        Assert.AreEqual(contentType, response.Content.Headers.ContentType?.MediaType);
        Assert.IsGreaterThan(0, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [TestMethod]
    [DataRow("uploader.js")]
    [DataRow("clickable-row.js")]
    [DataRow("auto-submit.js")]
    [DataRow("file-upload.js")]
    [DataRow("jobs.js")]
    [DataRow("delete-account.js")]
    [DataRow("system.js")]
    [DataRow("home.js")]
    public async Task ServesExternalizedApplicationScripts(string scriptName)
    {
        var response = await Http.GetAsync($"/scripts/{scriptName}");
        response.EnsureSuccessStatusCode();
        Assert.AreEqual("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.IsGreaterThan(0, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [TestMethod]
    public void RazorViewsContainNoInlineScriptsOrInlineEventHandlers()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aiursoft.Kahla.sln")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Could not locate repository root containing Aiursoft.Kahla.sln.");

        var viewsRoot = Path.Combine(dir.FullName, "src", "Aiursoft.Kahla", "Views");
        var viewFiles = Directory.GetFiles(viewsRoot, "*.cshtml", SearchOption.AllDirectories);
        Assert.IsGreaterThan(0, viewFiles.Length);

        var violations = new List<string>();
        foreach (var viewFile in viewFiles)
        {
            var content = File.ReadAllText(viewFile);
            var relativePath = Path.GetRelativePath(dir.FullName, viewFile);
            if (InlineScriptTagRegex().IsMatch(content))
            {
                violations.Add($"{relativePath}: contains inline <script> tag without src");
            }
            if (InlineEventHandlerRegex().IsMatch(content))
            {
                violations.Add($"{relativePath}: contains inline DOM event handler attribute");
            }
        }

        Assert.AreEqual(0, violations.Count,
            "Found inline scripts or inline DOM event handlers:\n" + string.Join("\n", violations));
    }
}

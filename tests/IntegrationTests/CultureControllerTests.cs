using System.Net;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class CultureControllerTests : TestBase
{
    [TestMethod]
    public async Task SetCultureGetIsRejectedWithMethodNotAllowed()
    {
        var response = await Http.GetAsync("/Culture/Set?culture=en&returnUrl=/");

        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.IsFalse(response.Headers.Contains("Set-Cookie"));
    }

    [TestMethod]
    public async Task SetCulture()
    {
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["culture"] = "zh-CN",
            ["returnUrl"] = "/"
        });
        var response = await Http.PostAsync("/Culture/Set", content);

        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.AreEqual("/", response.Headers.Location?.OriginalString);
        Assert.IsTrue(response.Headers.TryGetValues("Set-Cookie", out var cookies) &&
                      cookies.Any(c => c.Contains(".AspNetCore.Culture")));
    }

    [TestMethod]
    public async Task SetCultureEmpty()
    {
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["culture"] = string.Empty,
            ["returnUrl"] = "/"
        });
        var response = await Http.PostAsync("/Culture/Set", content);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    [DataRow("zh-CN&returnUrl=/Tips/Detail/8")]
    [DataRow("not/a/culture")]
    public async Task SetCultureInvalid(string culture)
    {
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["culture"] = culture,
            ["returnUrl"] = "/"
        });
        var response = await Http.PostAsync("/Culture/Set", content);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsFalse(response.Headers.Contains("Set-Cookie"));
    }

    [TestMethod]
    public async Task SetCultureNonLocalReturn()
    {
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["culture"] = "en",
            ["returnUrl"] = "https://google.com"
        });
        var response = await Http.PostAsync("/Culture/Set", content);

        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.AreEqual("/", response.Headers.Location?.OriginalString);
    }

    [TestMethod]
    public async Task RobotsTxtDisallowsCultureSet()
    {
        var response = await Http.GetAsync("/robots.txt");
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();

        StringAssert.Contains(text, "User-agent: *");
        StringAssert.Contains(text, "Disallow: /Culture/");
    }

    [TestMethod]
    public async Task PagesDoNotEmitCrawlableCultureSetLinks()
    {
        var homeResponse = await Http.GetAsync("/");
        homeResponse.EnsureSuccessStatusCode();
        var homeHtml = await homeResponse.Content.ReadAsStringAsync();
        Assert.IsFalse(homeHtml.Contains("href=\"/Culture/Set", StringComparison.OrdinalIgnoreCase),
            "Home page must not contain crawlable GET links to /Culture/Set.");
        StringAssert.Contains(homeHtml, "action=\"/Culture/Set");

        await RegisterAndLoginAsync();
        var dashResponse = await Http.GetAsync("/Dashboard/Index");
        dashResponse.EnsureSuccessStatusCode();
        var dashHtml = await dashResponse.Content.ReadAsStringAsync();
        Assert.IsFalse(dashHtml.Contains("href=\"/Culture/Set", StringComparison.OrdinalIgnoreCase),
            "Dashboard page must not contain crawlable GET links to /Culture/Set.");
        StringAssert.Contains(dashHtml, "<form method=\"post\" action=\"/Culture/Set\" class=\"m-0\">");
        StringAssert.Contains(dashHtml, "<button type=\"submit\" name=\"culture\" value=\"zh-CN\" class=\"dropdown-item\">");
    }
}

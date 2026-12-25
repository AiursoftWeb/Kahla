using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.Kahla.Tests.BrowserTests;

[TestClass]
public class ExternalizedScriptsTests : BrowserTestBase
{
    [TestMethod]
    public async Task ClickableRowNavigatesAndPreservesNestedLinkClicks()
    {
        await SignInThroughBrowserAsync();

        // Permissions/Index -> Permissions/Details via row click
        await NavigateAsync("/Permissions/Index");
        var firstPermissionRow = Page.Locator("tr.clickable-row").First;
        await Expect(firstPermissionRow).ToBeVisibleAsync();
        await firstPermissionRow.Locator("td").First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Permissions/Details\\?key=", RegexOptions.IgnoreCase));

        // Permissions/Details -> Roles/Details via role row click
        var firstRoleInPermission = Page.Locator("tr.clickable-row[data-href*='/Roles/Details']").First;
        await Expect(firstRoleInPermission).ToBeVisibleAsync();
        await firstRoleInPermission.Locator("td").First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Roles/Details/", RegexOptions.IgnoreCase));

        // Roles/Index -> nested Edit link must NOT be hijacked by row click
        await NavigateAsync("/Roles/Index");
        var firstRoleRow = Page.Locator("tr.clickable-row").First;
        await Expect(firstRoleRow).ToBeVisibleAsync();
        await firstRoleRow.Locator("a[href*='/Roles/Edit']").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Roles/Edit/", RegexOptions.IgnoreCase));

        // Roles/Index -> clicking row cell navigates to Roles/Details
        await NavigateAsync("/Roles/Index");
        await Page.Locator("tr.clickable-row").First.Locator("td").First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Roles/Details/", RegexOptions.IgnoreCase));

        // Users/Index -> clicking row cell navigates to Users/Details
        await NavigateAsync("/Users/Index");
        var firstUserRow = Page.Locator("tr.clickable-row").First;
        await Expect(firstUserRow).ToBeVisibleAsync();
        await firstUserRow.Locator("td").Nth(1).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Users/Details/", RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public async Task MarketingFooterLanguageSelectorAutoSubmits()
    {
        var homeScript = Page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/scripts/home.js");
        var autoSubmitScript = Page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/scripts/auto-submit.js");
        await NavigateAsync("/");
        foreach (var resp in await Task.WhenAll(homeScript, autoSubmitScript))
        {
            Assert.IsTrue(resp.Ok || resp.Status == 304, $"{resp.Url}: HTTP {resp.Status}");
        }

        var cultureSelect = Page.Locator("footer select[name='culture'][data-auto-submit='true']");
        await Expect(cultureSelect).ToBeVisibleAsync();
        await Page.RunAndWaitForResponseAsync(
            () => cultureSelect.SelectOptionAsync("zh-CN"),
            response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath == "/Culture/Set");
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("lang", "zh-CN");
    }

    [TestMethod]
    public async Task GlobalSettingsAutoSubmitAndFileUploadRenderCleanly()
    {
        await SignInThroughBrowserAsync();

        var autoSubmitScript = Page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/scripts/auto-submit.js");
        var fileUploadScript = Page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/scripts/file-upload.js");
        await NavigateAsync("/GlobalSettings/Index");
        foreach (var resp in await Task.WhenAll(autoSubmitScript, fileUploadScript))
        {
            Assert.IsTrue(resp.Ok || resp.Status == 304, $"{resp.Url}: HTTP {resp.Status}");
        }

        // Dropify initialized by externalized file-upload.js
        await Expect(Page.Locator(".dropify-wrapper").First).ToBeVisibleAsync();

        // Auto-submit select submits to /GlobalSettings/Edit and persists
        var select = Page.Locator("select[name='Value'][data-auto-submit='true']").First;
        await Expect(select).ToBeVisibleAsync();
        var originalValue = await select.InputValueAsync();
        var targetValue = originalValue == "True" ? "False" : "True";

        await Page.RunAndWaitForResponseAsync(
            () => select.SelectOptionAsync(targetValue),
            response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath == "/GlobalSettings/Edit");
        await Expect(Page.Locator("select[name='Value'][data-auto-submit='true']").First).ToHaveValueAsync(targetValue);
    }

    [TestMethod]
    public async Task DeleteAccountCountdownTicksDownInBrowser()
    {
        await SignInThroughBrowserAsync();

        var script = Page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/scripts/delete-account.js");
        await NavigateAsync("/Manage/DeleteAccount");
        var resp = await script;
        Assert.IsTrue(resp.Ok || resp.Status == 304, $"{resp.Url}: HTTP {resp.Status}");

        var deleteBtn = Page.Locator("#delete-btn");
        var countdown = Page.Locator("#countdown");
        await Expect(deleteBtn).ToBeDisabledAsync();
        await Expect(countdown).ToHaveTextAsync(new Regex("^(10|9)$"));
        await Expect(countdown).Not.ToHaveTextAsync("10", new LocatorAssertionsToHaveTextOptions { Timeout = 5000 });
    }

    [TestMethod]
    public async Task JobsAndSystemPagesLoadExternalizedScriptsCleanly()
    {
        await SignInThroughBrowserAsync();

        var jobsScript = Page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/scripts/jobs.js");
        await NavigateAsync("/Jobs/Index");
        var jobsResp = await jobsScript;
        Assert.IsTrue(jobsResp.Ok || jobsResp.Status == 304, $"{jobsResp.Url}: HTTP {jobsResp.Status}");

        var systemScript = Page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/scripts/system.js");
        await NavigateAsync("/System/Index");
        var systemResp = await systemScript;
        Assert.IsTrue(systemResp.Ok || systemResp.Status == 304, $"{systemResp.Url}: HTTP {systemResp.Status}");

        var restartBtn = Page.Locator("#restartConfirmModal .btn-restart");
        await Expect(restartBtn).ToHaveAttributeAsync("data-restarting-text", new Regex(".+"));
        await Expect(restartBtn).ToHaveAttributeAsync("data-reloading-text", new Regex(".+"));
    }

    [TestMethod]
    public async Task ErrorPageOnlyShowsLocalReturnUrlInBrowser()
    {
        await NavigateAsync("/Error/Code403?returnUrl=%2FDashboard%2FIndex");
        var retryLink = Page.Locator("main a.btn[href='/Dashboard/Index']");
        await Expect(retryLink).ToBeVisibleAsync();

        await NavigateAsync("/Error/Code403?returnUrl=https%3A%2F%2Fevil.example%2Fphish");
        await Expect(Page.Locator("a[href*='evil.example']")).ToHaveCountAsync(0);
    }

    private async Task SignInThroughBrowserAsync()
    {
        await NavigateAsync("/Manage/Index");
        await Expect(Page).ToHaveURLAsync(new Regex("/Account/Login\\?", RegexOptions.IgnoreCase));

        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Manage/Index(?:\\?.*)?$", RegexOptions.IgnoreCase));
    }

    private async Task NavigateAsync(string path)
    {
        var response = await Page.GotoAsync(path);
        Assert.IsNotNull(response);
        Assert.IsTrue(response.Ok, $"{path}: HTTP {response.Status}");
    }
}

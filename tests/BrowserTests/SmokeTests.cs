using System.Text.RegularExpressions;
using Microsoft.Playwright;
using SkiaSharp;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.Kahla.Tests.BrowserTests;

[TestClass]
public class SmokeTests : BrowserTestBase
{
    [TestMethod]
    public async Task HomeAndDashboardRenderWithLocalAssets()
    {
        await NavigateAsync("/");
        await Expect(Page.Locator("#main-slogan")).ToBeVisibleAsync();
        await Expect(Page.Locator("#EmailOrUserName")).ToBeVisibleAsync();

        const string assetRoot = "/node_modules/@aiursoft/uistack/dist/";
        var css = Page.WaitForResponseAsync(response => new Uri(response.Url).AbsolutePath == assetRoot + "css/app.css");
        var js = Page.WaitForResponseAsync(response => new Uri(response.Url).AbsolutePath == assetRoot + "js/app.js");
        await NavigateAsync("/Dashboard/Index");
        await Expect(Page.Locator("h1.display-4")).ToBeVisibleAsync();
        foreach (var response in await Task.WhenAll(css, js))
        {
            Assert.IsTrue(response.Ok || response.Status == 304, $"{response.Url}: HTTP {response.Status}");
        }
    }

    [TestMethod]
    public async Task ConsumerShellAboutAdminButtonRespectsPermissions()
    {
        // Admin signs in directly on "/" and lands on /app#/conversations
        await NavigateAsync("/");
        await Page.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await Page.Locator("#Password").FillAsync("Admin@123456!");
        await Page.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("#kahla-user-email")).ToHaveTextAsync("admin@default.com");

        // Admin sees the Admin button on /app#/about and can jump to /Dashboard/Index
        await Page.Locator("a.kahla-nav-link[data-route='about']").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/about$", RegexOptions.IgnoreCase));
        var adminBtn = Page.Locator("#about-admin-btn");
        await Expect(adminBtn).ToBeVisibleAsync();
        await adminBtn.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Dashboard/Index$", RegexOptions.IgnoreCase));

        // Admin can jump back to /app from the ERP dashboard
        await Page.Locator("a[href='/app']").First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));

        // Sign out and register a regular consumer user who must NOT see Admin button
        await Page.Locator("form[action='/Account/LogOff'] button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/$", RegexOptions.IgnoreCase));

        var email = $"consumer-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("#kahla-user-email")).ToHaveTextAsync(email);

        await Page.Locator("a.kahla-nav-link[data-route='about']").ClickAsync();
        await Expect(Page.Locator("#view-about")).ToBeVisibleAsync();
        await Expect(Page.Locator("#about-admin-btn")).ToBeHiddenAsync();
    }

    [TestMethod]
    public async Task LocalLoginGrantsAccessToProtectedPage()
    {
        await SignInThroughBrowserAsync();
        await NavigateAsync("/Manage/Index");
        await Expect(Page).ToHaveURLAsync(new Regex("/Manage/Index$", RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public async Task AvatarCanBeUploadedAndReplacedThroughTheBrowser()
    {
        await SignInThroughBrowserAsync();
        var changeAvatar = Page.Locator("a[href='/Manage/ChangeAvatar']");
        await changeAvatar.ClickAsync();
        await UploadAndSaveAvatarAsync("first-avatar.png", SKColors.Blue);
        await changeAvatar.ClickAsync();
        await ExpectCurrentAvatarAsync("first-avatar.png");

        await UploadAndSaveAvatarAsync("replacement-avatar.png", SKColors.Red);
        await changeAvatar.ClickAsync();
        await ExpectCurrentAvatarAsync("replacement-avatar.png");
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

    private async Task UploadAndSaveAvatarAsync(string name, SKColor color)
    {
        using var bitmap = new SKBitmap(32, 32);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var avatarPath = $"avatar/{name}";
        var form = Page.Locator("form[action='/Manage/ChangeAvatar']");
        var uploader = form.Locator(".dropify-wrapper");
        await Expect(uploader).ToBeVisibleAsync();

        var upload = await Page.RunAndWaitForResponseAsync(
            () => uploader.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
            {
                Name = name,
                MimeType = "image/png",
                Buffer = png.ToArray()
            }),
            response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath == "/upload/avatar");
        Assert.IsTrue(upload.Ok, $"Avatar upload returned HTTP {upload.Status}.");
        await Expect(uploader.Locator(".dropify-render img[src^='data:image/png']")).ToBeVisibleAsync();
        await Expect(form.Locator("input[name=AvatarUrl]")).ToHaveValueAsync(avatarPath);

        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Manage(?:/Index)?\\?Message=ChangeAvatarSuccess$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator(".alert-success[role=alert]")).ToBeVisibleAsync();
    }

    private async Task ExpectCurrentAvatarAsync(string name)
    {
        var avatar = Page.Locator($"img.rounded-circle[src$='/download/avatar/{name}?w=256&square=true']");
        await Expect(avatar).ToBeVisibleAsync();
        await Expect(avatar).ToHaveJSPropertyAsync("complete", true);
        Assert.IsTrue(await avatar.EvaluateAsync<int>("img => img.naturalWidth") > 0,
            $"The saved avatar {name} did not load as an image.");
    }

    private async Task NavigateAsync(string path)
    {
        var response = await Page.GotoAsync(path);
        Assert.IsNotNull(response);
        Assert.IsTrue(response.Ok, $"{path}: HTTP {response.Status}");
    }
}

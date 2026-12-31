using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Newtonsoft.Json;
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
        await Expect(Page.Locator("#landing-sign-in-btn")).ToBeVisibleAsync();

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
        await Page.Locator("#landing-sign-in-btn").ClickAsync();
        await Page.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await Page.Locator("#Password").FillAsync("Admin@123456!");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);
        await Expect(Page.Locator("#kahla-user-email")).ToHaveTextAsync("admin@default.com");

        // Admin sees the Admin button on /app#/about and can jump to /Dashboard/Index
        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='about']").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/about$", RegexOptions.IgnoreCase));
        var adminBtn = Page.Locator("#about-admin-btn");
        await Expect(adminBtn).ToBeVisibleAsync();
        await adminBtn.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Dashboard/Index$", RegexOptions.IgnoreCase));

        // Admin can jump back to /app from the ERP dashboard
        await Page.Locator("a[href='/app']").First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        // Sign out and register a regular consumer user who must NOT see Admin button
        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("form[action='/Account/LogOff'] button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/$", RegexOptions.IgnoreCase));

        var email = $"consumer-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);
        await Expect(Page.Locator("#kahla-user-email")).ToHaveTextAsync(email);

        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='about']").ClickAsync();
        await Expect(Page.Locator("#view-about")).ToBeVisibleAsync();
        await Expect(Page.Locator("#about-admin-btn")).ToBeHiddenAsync();
    }

    [TestMethod]
    public async Task ConsumerAngularChatRealtimeOfflineOutboxAndMediaFlow()
    {
        // 1. Register a fresh user and enter /app#/conversations
        await NavigateAsync("/");
        var email = $"tunnel-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);
        await Expect(Page.Locator("#kahla-user-email")).ToHaveTextAsync(email);
        await Expect(Page.Locator("#kahla-conn-status")).ToHaveAttributeAsync("data-state", "connected");

        // 2. Verify /app/-scoped Service Worker, manifest, and official Kahla brand icons are served cleanly
        var swResp = await Page.APIRequest.GetAsync("/app/sw.js");
        Assert.IsTrue(swResp.Ok, $"/app/sw.js returned HTTP {swResp.Status}");
        var manifestResp = await Page.APIRequest.GetAsync("/app/manifest.webmanifest");
        Assert.IsTrue(manifestResp.Ok, $"/app/manifest.webmanifest returned HTTP {manifestResp.Status}");
        var iconResp = await Page.APIRequest.GetAsync("/app/icons/192x192.png");
        Assert.IsTrue(iconResp.Ok, $"/app/icons/192x192.png returned HTTP {iconResp.Status}");
        var favResp = await Page.APIRequest.GetAsync("/favicon.ico");
        Assert.IsTrue(favResp.Ok, $"/favicon.ico returned HTTP {favResp.Status}");
        var favNotifyResp = await Page.APIRequest.GetAsync("/favicon_notify.ico");
        Assert.IsTrue(favNotifyResp.Ok, $"/favicon_notify.ico returned HTTP {favNotifyResp.Status}");

        // 2b. Switch through all 12 themes (6 palettes x light/dark) via Me -> Theme chip picker and verify
        // live meta[name='theme-color'] exactly matches each theme's --header-bg top color stop (including reload)
        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='theme']").ClickAsync();
        await Expect(Page.Locator("#view-theme")).ToBeVisibleAsync();
        var expectedThemes = new (string Color, string Mode, string ExpectedHex)[]
        {
            ("kahla", "light", "#18a4f9"),
            ("kahla", "dark", "#18a4f9"),
            ("sakura", "light", "#cf4c78"),
            ("sakura", "dark", "#cf4c78"),
            ("violet", "light", "#5f4b8b"),
            ("violet", "dark", "#5f4b8b"),
            ("crimson", "light", "#df2710"),
            ("crimson", "dark", "#c92014"),
            ("grass", "light", "#409344"),
            ("grass", "dark", "#409344"),
            ("yellow", "light", "#d4a00a"),
            ("yellow", "dark", "#c99708")
        };
        foreach (var (color, mode, expectedHex) in expectedThemes)
        {
            await Page.Locator($"[data-theme-color='{color}']").ClickAsync();
            await Page.Locator($"[data-theme-mode='{mode}']").ClickAsync();
            await Expect(Page.Locator("html")).ToHaveClassAsync(new Regex($"theme-{color}-{mode}"));
            await Expect(Page.Locator("meta[name='theme-color']")).ToHaveAttributeAsync("content", expectedHex);
            var headerBg = await Page.EvaluateAsync<string>(
                "() => getComputedStyle(document.documentElement).getPropertyValue('--header-bg').trim().toLowerCase()");
            StringAssert.Contains(headerBg, expectedHex, $"--header-bg top stop mismatch for {color}-{mode}: {headerBg}");
        }

        // Verify cold reload keeps Crimson Dark theme-color aligned via theme-init.js
        await Page.Locator("[data-theme-color='crimson']").ClickAsync();
        await Page.Locator("[data-theme-mode='dark']").ClickAsync();
        await Expect(Page.Locator("meta[name='theme-color']")).ToHaveAttributeAsync("content", "#c92014");
        await Page.ReloadAsync();
        await Expect(Page.Locator("#view-theme")).ToBeVisibleAsync();
        await Expect(Page.Locator("html")).ToHaveClassAsync(new Regex("theme-crimson-dark"));
        await Expect(Page.Locator("meta[name='theme-color']")).ToHaveAttributeAsync("content", "#c92014");

        await Page.Locator("[data-theme-color='kahla']").ClickAsync();
        await Page.Locator("[data-theme-mode='auto']").ClickAsync();
        await Page.Locator("a.kahla-nav-link[data-route='conversations']").ClickAsync();

        // 3. Create a group and send an online message
        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Offline Tunnel Squad");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations/\\d+$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Offline Tunnel Squad");

        await Page.Locator("#chat-composer-input").FillAsync("Hello from online ArrayDb!");
        await Page.Locator("#chat-send-btn").ClickAsync();
        var msg0 = Page.Locator("[data-offset='0']");
        await Expect(msg0).ToBeVisibleAsync();
        await Expect(msg0).ToContainTextAsync("Hello from online ArrayDb!");

        // 4. Reload and confirm IndexedDB + WS catch-up preserves history
        await Page.ReloadAsync();
        await Expect(Page.Locator("#kahla-conn-status")).ToHaveAttributeAsync("data-state", "connected");
        await Expect(Page.Locator("[data-offset='0']")).ToContainTextAsync("Hello from online ArrayDb!");

        // 5. Simulate high-speed rail tunnel: go offline, queue message, switch routes, switch back
        await Page.Context.SetOfflineAsync(true);
        try
        {
            await Expect(Page.Locator("#kahla-conn-status")).ToHaveAttributeAsync("data-state", "offline");
            await Page.Locator("#chat-composer-input").FillAsync("Queued inside railway tunnel!");
            await Page.Locator("#chat-send-btn").ClickAsync();

            var pendingBubble = Page.Locator("[data-outbox-id][data-status='pending']");
            await Expect(pendingBubble).ToBeVisibleAsync();
            await Expect(pendingBubble).ToContainTextAsync("Queued inside railway tunnel!");

            // Switch away to Me -> About and back to Conversations -> thread while STILL offline
            await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
            await Page.Locator("a[data-route='about']").ClickAsync();
            await Expect(Page.Locator("#view-about")).ToBeVisibleAsync();
            await Page.Locator("a.kahla-nav-link[data-route='conversations']").ClickAsync();
            await Page.Locator(".thread-item", new() { HasTextString = "Offline Tunnel Squad" }).ClickAsync();

            // Both confirmed history and pending outbox must render from IndexedDB while offline
            await Expect(Page.Locator("[data-offset='0']")).ToContainTextAsync("Hello from online ArrayDb!");
            await Expect(Page.Locator("[data-outbox-id][data-status='pending']")).ToContainTextAsync("Queued inside railway tunnel!");
        }
        finally
        {
            // 6. Exit tunnel: come back online and confirm automatic WS reconnect + outbox flush
            await Page.Context.SetOfflineAsync(false);
        }

        await Expect(Page.Locator("#kahla-conn-status")).ToHaveAttributeAsync("data-state", "connected");
        var msg1 = Page.Locator("[data-offset='1']");
        await Expect(msg1).ToBeVisibleAsync();
        await Expect(msg1).ToContainTextAsync("Queued inside railway tunnel!");
        await Expect(Page.Locator("[data-outbox-id]")).ToHaveCountAsync(0);

        // 7. Upload a private Vault PNG image and verify signed thumbnail loads cleanly
        using var bitmap = new SKBitmap(32, 32);
        bitmap.Erase(SKColors.DeepSkyBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        await Page.Locator("#chat-file-input").SetInputFilesAsync(new FilePayload
        {
            Name = "tunnel-photo.png",
            MimeType = "image/png",
            Buffer = png.ToArray()
        });

        var uploadedImg = Page.Locator("[data-offset='2'] img.seg-image");
        await Expect(uploadedImg).ToBeVisibleAsync();
        await Expect(uploadedImg).ToHaveAttributeAsync("src", new Regex("/download-private/chat/\\d+/.*token=.*w=512"));
        await Expect(uploadedImg).ToHaveJSPropertyAsync("complete", true);
        Assert.IsTrue(await uploadedImg.EvaluateAsync<int>("img => img.naturalWidth") > 0,
            "Uploaded private Vault chat image did not render.");

        // 8. Verify mobile 390px viewport has zero horizontal overflow
        await Page.SetViewportSizeAsync(390, 844);
        var hasOverflow = await Page.EvaluateAsync<bool>(
            "() => document.documentElement.scrollWidth > window.innerWidth");
        Assert.IsFalse(hasOverflow, "Mobile 390px viewport should have zero horizontal overflow.");
    }

    [TestMethod]
    public async Task OwnerErpModerationAndThreadsGovernanceFlow()
    {
        await NavigateAsync("/");
        await Page.Locator("#landing-sign-in-btn").ClickAsync();
        await Page.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await Page.Locator("#Password").FillAsync("Admin@123456!");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await NavigateAsync("/Dashboard/Index");
        await Expect(Page.Locator("h1.display-4")).ToBeVisibleAsync();
        await Expect(Page.Locator("text=Moderation & Governance")).ToBeVisibleAsync();
        await Expect(Page.Locator("text=ArrayDb Partitions")).ToBeVisibleAsync();

        await Page.Locator("a.btn[href^='/Reports']").First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Reports(?:/Index)?$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("h3:has-text('Abuse Reports')")).ToBeVisibleAsync();

        await NavigateAsync("/Threads/Index");
        await Expect(Page.Locator("h3:has-text('Chat Threads')")).ToBeVisibleAsync();

        await NavigateAsync("/GlobalSettings/Index");
        await Expect(Page.Locator("text=AllowUserCreateGroup")).ToBeVisibleAsync();
        await Expect(Page.Locator("text=MaxChatAttachmentSizeMb")).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task GroupDefaultNineGridAvatarRendersAndRespectsPrivacy()
    {
        static byte[] MakePng(SKColor color)
        {
            using var bitmap = new SKBitmap(24, 24);
            bitmap.Erase(color);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        async Task<(HttpClient Client, string Email)> RegisterWithAvatarAsync(string prefix, SKColor color)
        {
            var handler = new HttpClientHandler
            {
                CookieContainer = new CookieContainer(),
                AllowAutoRedirect = false
            };
            var client = new HttpClient(handler) { BaseAddress = Http.BaseAddress };
            var regPage = await client.GetStringAsync("/Account/Register");
            var tokenMatch = Regex.Match(regPage, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
            Assert.IsTrue(tokenMatch.Success, "Missing CSRF token on /Account/Register");

            var email = $"{prefix}-{Guid.NewGuid():N}"[..20] + "@aiursoft.com";
            const string password = "Test-Password-123";
            var regResp = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Email"] = email,
                ["Password"] = password,
                ["ConfirmPassword"] = password,
                ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
            }));
            Assert.AreEqual(HttpStatusCode.Found, regResp.StatusCode);
            await AcceptCurrentLegalTermsAsync(client);

            var grantResp = await client.PostAsync("/api/storage/avatar/upload-token", null);
            grantResp.EnsureSuccessStatusCode();
            var grantJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await grantResp.Content.ReadAsStringAsync())!;
            var uploadUrl = (grantJson["UploadUrl"] ?? grantJson["uploadUrl"])!.ToString()!;

            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(MakePng(color)), "file", $"{prefix}.png");
            var upResp = await client.PostAsync(uploadUrl, form);
            upResp.EnsureSuccessStatusCode();
            var upJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await upResp.Content.ReadAsStringAsync())!;
            var avatarPath = (upJson["Path"] ?? upJson["path"])!.ToString()!;

            var prefResp = await client.PutAsJsonAsync("/api/session/preferences", new { avatarRelativePath = avatarPath });
            prefResp.EnsureSuccessStatusCode();
            return (client, email);
        }

        var (ownerClient, ownerEmail) = await RegisterWithAvatarAsync("gridown", SKColors.RoyalBlue);
        var (member1Client, member1Email) = await RegisterWithAvatarAsync("gridm1", SKColors.DeepPink);
        var (member2Client, _) = await RegisterWithAvatarAsync("gridm2", SKColors.ForestGreen);
        using (ownerClient)
        using (member1Client)
        using (member2Client)
        {
            var createResp = await ownerClient.PostAsJsonAsync("/api/threads/group", new
            {
                name = "Nine Grid Squad",
                allowDirectJoinWithoutInvitation = true,
                allowSearchByName = true,
                allowMemberSoftInvitation = true,
                allowMembersSendMessages = true,
                allowMembersEnlistAllMembers = true
            });
            createResp.EnsureSuccessStatusCode();
            var createJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await createResp.Content.ReadAsStringAsync())!;
            var threadId = Convert.ToInt32(createJson["Id"] ?? createJson["id"]);

            (await member1Client.PostAsync($"/api/threads/{threadId}/join", null)).EnsureSuccessStatusCode();
            (await member2Client.PostAsync($"/api/threads/{threadId}/join", null)).EnsureSuccessStatusCode();

            // Owner sees 3-tile grid in conversation list and thread drawer
            await NavigateAsync("/");
            await Page.Locator("#landing-sign-in-btn").ClickAsync();
            await Page.Locator("#EmailOrUserName").FillAsync(ownerEmail);
            await Page.Locator("#Password").FillAsync("Test-Password-123");
            await Page.Locator("main button[type=submit]").ClickAsync();
            await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
            await AcceptLegalGateIfVisibleAsync(Page);

            var threadRow = Page.Locator($".thread-item[data-thread-id='{threadId}']");
            var listGrid = threadRow.Locator(".avatar-grid[data-grid-count='3']");
            await Expect(listGrid).ToBeVisibleAsync();
            var tiles = listGrid.Locator("img.avatar-grid-tile");
            await Expect(tiles).ToHaveCountAsync(3);
            for (var i = 0; i < 3; i++)
            {
                var tile = tiles.Nth(i);
                await Expect(tile).ToHaveJSPropertyAsync("complete", true);
                Assert.IsTrue(await tile.EvaluateAsync<int>("img => img.naturalWidth") > 0, $"Grid tile {i} failed to load.");
            }

            await threadRow.ClickAsync();
            await Page.Locator("#btn-thread-menu").ClickAsync();
            await Page.Locator("#btn-thread-info").ClickAsync();
            await Expect(Page.Locator("kahla-thread-drawer .avatar-grid[data-grid-count='3']")).ToBeVisibleAsync();

            // Hide member list -> regular member sees default single avatar instead of 9-grid
            var hideResp = await ownerClient.PutAsJsonAsync($"/api/threads/{threadId}", new
            {
                allowMembersEnlistAllMembers = false
            });
            hideResp.EnsureSuccessStatusCode();

            await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
            await Page.Locator("form[action='/Account/LogOff'] button[type=submit]").ClickAsync();
            await Expect(Page).ToHaveURLAsync(new Regex("/$", RegexOptions.IgnoreCase));
            await Page.Locator("#landing-sign-in-btn").ClickAsync();

            await Page.Locator("#EmailOrUserName").FillAsync(member1Email);
            await Page.Locator("#Password").FillAsync("Test-Password-123");
            await Page.Locator("main button[type=submit]").ClickAsync();
            await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
            await AcceptLegalGateIfVisibleAsync(Page);

            var memberRow = Page.Locator($".thread-item[data-thread-id='{threadId}']");
            await Expect(memberRow).ToBeVisibleAsync();
            await Expect(memberRow.Locator(".avatar-grid")).ToHaveCountAsync(0);
            await Expect(memberRow.Locator("img.avatar-single")).ToBeVisibleAsync();
        }
    }

    [TestMethod]
    public async Task ConsumerForwardGalleryShareTargetAndDrawerTagsFlow()
    {
        await NavigateAsync("/");
        var email = $"stage8-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        // Create Source Group
        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Gallery Source");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Gallery Source");
        var sourceThreadId = int.Parse(Regex.Match(Page.Url, @"/conversations/(\d+)").Groups[1].Value);

        // Create Target Group
        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Forward Target");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Forward Target");
        var targetThreadId = int.Parse(Regex.Match(Page.Url, @"/conversations/(\d+)").Groups[1].Value);
        Assert.AreNotEqual(sourceThreadId, targetThreadId);

        // Switch back to Source Group and upload a private Vault PNG
        await Page.Locator($".thread-item[data-thread-id='{sourceThreadId}']").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Gallery Source");

        using var bitmap = new SKBitmap(32, 32);
        bitmap.Erase(SKColors.MediumPurple);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        await Page.Locator("#chat-file-input").SetInputFilesAsync(new FilePayload
        {
            Name = "gallery-shot.png",
            MimeType = "image/png",
            Buffer = png.ToArray()
        });
        await Expect(Page.Locator("[data-offset='0'] img.seg-image")).ToBeVisibleAsync();

        // Open Thread Info drawer -> Media & Files tab -> verify thumbnail loads
        await Page.Locator("#btn-thread-menu").ClickAsync();
        await Page.Locator("#btn-thread-info").ClickAsync();
        await Page.Locator("#drawer-tab-media").ClickAsync();
        var galleryImg = Page.Locator("kahla-thread-drawer img.media-thumb-img");
        await Expect(galleryImg).ToBeVisibleAsync();
        await Expect(galleryImg).ToHaveJSPropertyAsync("complete", true);
        Assert.IsTrue(await galleryImg.EvaluateAsync<int>("img => img.naturalWidth") > 0, "Drawer gallery thumbnail failed to load.");
        await Page.Locator("kahla-thread-drawer button[aria-label='Close conversation info']").ClickAsync();

        // Forward the image message to Target Group and verify isolated Vault path
        var msg0 = Page.Locator("[data-offset='0']");
        await msg0.HoverAsync();
        await msg0.Locator("button[aria-label='Forward message']").ClickAsync();
        await Expect(Page.Locator("#forward-modal")).ToBeVisibleAsync();
        await Page.Locator($"#forward-modal [data-forward-thread-id='{targetThreadId}']").ClickAsync();
        await Expect(Page.Locator("#forward-modal")).ToBeHiddenAsync();

        await Page.Locator($".thread-item[data-thread-id='{targetThreadId}']").ClickAsync();
        var forwardedImg = Page.Locator("[data-offset='0'] img.seg-image");
        await Expect(forwardedImg).ToBeVisibleAsync();
        await Expect(forwardedImg).ToHaveAttributeAsync("src", new Regex($"/download-private/chat/{targetThreadId}/.*token=.*w=512"));
        await Expect(forwardedImg).ToHaveJSPropertyAsync("complete", true);
        Assert.IsTrue(await forwardedImg.EvaluateAsync<int>("img => img.naturalWidth") > 0, "Forwarded image failed to load from target vault.");

        // Navigate via PWA share-target route and send to Target Group
        await NavigateAsync("/app/share-target?title=AnduinOS&url=https://www.anduinos.com");
        await Expect(Page.Locator("#view-share")).ToBeVisibleAsync();
        await Expect(Page.Locator("#share-message-input")).ToHaveValueAsync("AnduinOS\nhttps://www.anduinos.com");
        await Page.Locator($"[data-share-thread-id='{targetThreadId}']").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex($"/app#/conversations/{targetThreadId}$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("[data-offset='1']")).ToContainTextAsync("https://www.anduinos.com");
    }

    [TestMethod]
    public async Task ConsumerPresenceTypingInChatSearchAndCopyFlow()
    {
        async Task<(HttpClient Client, CookieContainer Cookies, string Email, string UserId)> RegisterApiUserAsync(string prefix)
        {
            var cookies = new CookieContainer();
            var handler = new HttpClientHandler
            {
                CookieContainer = cookies,
                AllowAutoRedirect = false
            };
            var client = new HttpClient(handler) { BaseAddress = Http.BaseAddress };
            var regPage = await client.GetStringAsync("/Account/Register");
            var tokenMatch = Regex.Match(regPage, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
            Assert.IsTrue(tokenMatch.Success, "Missing CSRF token on /Account/Register");

            var email = $"{prefix}-{Guid.NewGuid():N}"[..20] + "@aiursoft.com";
            const string password = "Test-Password-123";
            var regResp = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Email"] = email,
                ["Password"] = password,
                ["ConfirmPassword"] = password,
                ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
            }));
            Assert.AreEqual(HttpStatusCode.Found, regResp.StatusCode);
            await AcceptCurrentLegalTermsAsync(client);

            var meJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await client.GetStringAsync("/api/session/me"))!;
            return (client, cookies, email, meJson["id"]!.ToString()!);
        }

        var (aliceClient, _, aliceEmail, aliceId) = await RegisterApiUserAsync("s9e2ea");
        var (bobClient, bobCookies, _, _) = await RegisterApiUserAsync("s9e2eb");
        using (aliceClient)
        using (bobClient)
        {
            var dmResp = await bobClient.PostAsync($"/api/threads/direct/{aliceId}", null);
            dmResp.EnsureSuccessStatusCode();
            var dmJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await dmResp.Content.ReadAsStringAsync())!;
            var threadId = Convert.ToInt32(dmJson["Id"] ?? dmJson["id"]);

            await bobClient.PostAsJsonAsync($"/api/messages/{threadId}", new
            {
                commits = new[]
                {
                    new { content = "{\"version\":2,\"preview\":\"Zephyr quantum anchor phrase\",\"segments\":[{\"type\":\"text\",\"content\":\"Zephyr quantum anchor phrase\"}]}", preview = "Zephyr quantum anchor phrase" },
                    new { content = "{\"version\":2,\"preview\":\"Regular follow up\",\"segments\":[{\"type\":\"text\",\"content\":\"Regular follow up\"}]}", preview = "Regular follow up" }
                }
            });

            // Sign in as Alice in browser and open the DM thread
            await NavigateAsync("/");
            await Page.Locator("#landing-sign-in-btn").ClickAsync();
            await Page.Locator("#EmailOrUserName").FillAsync(aliceEmail);
            await Page.Locator("#Password").FillAsync("Test-Password-123");
            await Page.Locator("main button[type=submit]").ClickAsync();
            await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
            await AcceptLegalGateIfVisibleAsync(Page);

            var dmRow = Page.Locator($".thread-item[data-thread-id='{threadId}']");
            await Expect(dmRow).ToBeVisibleAsync();
            await dmRow.ClickAsync();
            await Expect(Page.Locator("#chat-header-status")).ToHaveTextAsync("Offline");

            // Bob connects WebSocket -> Alice sees Online and live typing indicator
            using var bobWs = new ClientWebSocket();
            var cookieHeader = bobCookies.GetCookieHeader(Http.BaseAddress!);
            if (!string.IsNullOrEmpty(cookieHeader))
            {
                bobWs.Options.SetRequestHeader("Cookie", cookieHeader);
            }

            await bobWs.ConnectAsync(new Uri($"ws://localhost:{Http.BaseAddress!.Port}/api/ws"), CancellationToken.None);
            await Expect(Page.Locator("#chat-header-status")).ToHaveTextAsync("Online");
            await Expect(dmRow.Locator(".presence-dot.online")).ToBeVisibleAsync();

            var subBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { type = "subscribe", threadId, take = 0 }));
            await bobWs.SendAsync(subBytes, WebSocketMessageType.Text, true, CancellationToken.None);
            var buf = new byte[4096];
            await bobWs.ReceiveAsync(buf, CancellationToken.None);

            var typingBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { type = "typing", threadId }));
            await bobWs.SendAsync(typingBytes, WebSocketMessageType.Text, true, CancellationToken.None);
            await Expect(Page.Locator("#chat-header-status")).ToContainTextAsync("is typing...");

            await bobWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            await Expect(Page.Locator("#chat-header-status")).ToHaveTextAsync("Offline");

            // In-chat offline IndexedDB search + jump-to-offset highlight + copy toast
            await Page.Locator("#btn-thread-menu").ClickAsync();
            await Page.Locator("#btn-search-messages").ClickAsync();
            await Expect(Page.Locator("#chat-search-bar")).ToBeVisibleAsync();
            await Page.Locator("#chat-search-input").FillAsync("Zephyr quantum");
            var hit = Page.Locator(".chat-search-hit[data-search-offset='0']");
            await Expect(hit).ToBeVisibleAsync();
            await hit.ClickAsync();
            await Expect(Page.Locator("[data-offset='0']")).ToHaveClassAsync(new Regex("highlighted"));

            var msg0 = Page.Locator("[data-offset='0']");
            await msg0.HoverAsync();
            await msg0.Locator(".side-copy-btn").ClickAsync();
            await Expect(Page.Locator("#kahla-toast")).ToContainTextAsync("Copied to clipboard");
        }
    }

    [TestMethod]
    public async Task MobileKeyboardViewportAutoGrowAndTouchActionsFlow()
    {
        await NavigateAsync("/");
        var email = $"mob-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Mobile Keyboard Test");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Mobile Keyboard Test");

        var composer = Page.Locator("#chat-composer-input");
        for (var i = 0; i < 3; i++)
        {
            await composer.FillAsync($"Mobile message {i}");
            await composer.PressAsync("Enter");
            await Expect(Page.Locator($"[data-offset='{i}']")).ToContainTextAsync($"Mobile message {i}");
        }

        await Page.SetViewportSizeAsync(390, 844);
        await Expect(Page.Locator(".chat-pane header.kahla-topbar")).ToBeVisibleAsync();

        // Tap bubble on mobile to reveal touch action buttons and activate Reply
        var msg2 = Page.Locator("[data-offset='2']");
        await msg2.Locator(".bubble-card").ClickAsync();
        var replyBtn = msg2.Locator("button[aria-label='Reply to message']");
        await Expect(replyBtn).ToBeVisibleAsync();
        await replyBtn.ClickAsync();
        await Expect(Page.Locator(".reply-banner")).ToBeVisibleAsync();

        // Simulate Android soft keyboard opening by shrinking viewport height to 460px
        await Page.SetViewportSizeAsync(390, 460);
        await composer.FillAsync("Line 1\nLine 2\nLine 3\nLine 4");
        await Page.WaitForTimeoutAsync(120);

        await Expect(composer).ToHaveAttributeAsync("enterkeyhint", "send");
        await Expect(Page.Locator("button[aria-label='Record voice message']")).ToBeHiddenAsync();
        await Expect(Page.Locator("button[aria-label='Attach media']")).ToBeHiddenAsync();
        await Expect(Page.Locator("#chat-send-btn")).ToBeVisibleAsync();

        var topbarBox = await Page.Locator(".chat-pane header.kahla-topbar").BoundingBoxAsync();
        var composerFooterBox = await Page.Locator("footer.composer-wrap").BoundingBoxAsync();
        var textareaBox = await composer.BoundingBoxAsync();
        var msg2Box = await msg2.BoundingBoxAsync();

        Assert.IsNotNull(topbarBox);
        Assert.IsNotNull(composerFooterBox);
        Assert.IsNotNull(textareaBox);
        Assert.IsNotNull(msg2Box);

        Assert.IsTrue(topbarBox.Y >= -1 && topbarBox.Y <= 2 && topbarBox.Y + topbarBox.Height <= 460,
            $"Topbar drifted off-screen: Y={topbarBox.Y}, H={topbarBox.Height}");
        Assert.IsTrue(composerFooterBox.Y >= 45 && composerFooterBox.Y + composerFooterBox.Height <= 462,
            $"Composer clipped by keyboard viewport: Y={composerFooterBox.Y}, H={composerFooterBox.Height}");
        Assert.IsTrue(textareaBox.Height > 60,
            $"Composer textarea did not auto-grow for 4 lines: H={textareaBox.Height}");
        Assert.IsTrue(msg2Box.Y + msg2Box.Height <= composerFooterBox.Y + 2,
            $"Latest message covered by composer: msgBottom={msg2Box.Y + msg2Box.Height}, composerTop={composerFooterBox.Y}");

        var hasOverflow = await Page.EvaluateAsync<bool>(
            "() => document.documentElement.scrollWidth > document.documentElement.clientWidth");
        Assert.IsFalse(hasOverflow, "Unexpected horizontal overflow on 390px mobile viewport.");

        // Verify mobile media popover shows Camera as leftmost tile without clipping on 390px
        await Page.SetViewportSizeAsync(390, 844);
        await Page.Locator("#chat-composer-input").FillAsync("");
        var attachBtn = Page.Locator("button[aria-label='Attach media']");
        await attachBtn.ClickAsync();
        var mediaPanel = Page.Locator(".media-panel");
        await Expect(mediaPanel).ToBeVisibleAsync();
        var tileLabels = await mediaPanel.Locator(".media-tile").AllInnerTextsAsync();
        CollectionAssert.AreEqual(
            new[] { "Camera", "Image", "Video", "File" },
            tileLabels.Select(t => t.Trim()).ToArray());
        var mediaPanelBox = await mediaPanel.BoundingBoxAsync();
        Assert.IsNotNull(mediaPanelBox);
        Assert.IsTrue(mediaPanelBox.X >= 0 && mediaPanelBox.X + mediaPanelBox.Width <= 390,
            $"Media panel overflowed 390px viewport: x={mediaPanelBox.X}, width={mediaPanelBox.Width}");
        var cameraInput = Page.Locator("#chat-camera-input");
        await Expect(cameraInput).ToHaveAttributeAsync("accept", "image/*");
        await Expect(cameraInput).ToHaveAttributeAsync("capture", "environment");
        await attachBtn.ClickAsync();
        await Expect(mediaPanel).ToBeHiddenAsync();

        // Verify mobile Thread Info drawer expands full-width without leaving a left gap
        await Page.Locator("#btn-thread-menu").ClickAsync();
        await Page.Locator("#btn-thread-info").ClickAsync();
        var drawer = Page.Locator("kahla-thread-drawer .drawer");
        await Expect(drawer).ToBeVisibleAsync();
        var drawerBox = await drawer.BoundingBoxAsync();
        Assert.IsNotNull(drawerBox);
        Assert.IsTrue(drawerBox.Width >= 388, $"Mobile drawer should be full-width, got {drawerBox.Width}px.");
    }

    [TestMethod]
    public async Task DoublePointerStrictLastPushedAndDisconnectRetryFlow()
    {
        await Page.AddInitScriptAsync("""
            (() => {
              const OriginalWebSocket = window.WebSocket;
              const nativeOnMessage = Object.getOwnPropertyDescriptor(OriginalWebSocket.prototype, 'onmessage');
              window.__kahlaWsPushes = [];
              window.__kahlaHoldMessages = false;
              window.__kahlaHeldFrames = [];
              window.__kahlaActiveSocket = null;
              window.__kahlaSubscribedCount = 0;
              window.__kahlaReleaseMessages = () => {
                window.__kahlaHoldMessages = false;
                const queue = window.__kahlaHeldFrames.splice(0);
                for (const item of queue) {
                  item.handler(item.event);
                }
              };
              window.__kahlaForceWsDrop = () => {
                if (window.__kahlaActiveSocket) {
                  window.__kahlaActiveSocket.close(4001, 'Simulated tunnel drop');
                }
              };

              class WrappedWebSocket extends OriginalWebSocket {
                constructor(url, protocols) {
                  super(url, protocols);
                  this.__isKahlaWs = typeof url === 'string' && url.includes('/api/ws');
                  if (this.__isKahlaWs) {
                    window.__kahlaActiveSocket = this;
                    const socket = this;
                    socket.__origOnMessage = null;
                    Object.defineProperty(socket, 'onmessage', {
                      configurable: true,
                      get() {
                        return socket.__origOnMessage;
                      },
                      set(fn) {
                        socket.__origOnMessage = fn;
                        nativeOnMessage.set.call(socket, (event) => {
                          if (typeof event.data === 'string') {
                            try {
                              const parsed = JSON.parse(event.data);
                              if (parsed.type === 'subscribed') {
                                window.__kahlaSubscribedCount++;
                              }
                              if (window.__kahlaHoldMessages && parsed.type === 'messages') {
                                window.__kahlaHeldFrames.push({ handler: fn, event });
                                return;
                              }
                            } catch {}
                          }
                          if (typeof fn === 'function') {
                            fn(event);
                          }
                        });
                      }
                    });
                  }
                }

                send(data) {
                  if (this.__isKahlaWs && typeof data === 'string') {
                    try {
                      const parsed = JSON.parse(data);
                      if (parsed.type === 'push') {
                        window.__kahlaWsPushes.push(parsed);
                      }
                    } catch {}
                  }
                  return super.send(data);
                }
              }

              window.WebSocket = WrappedWebSocket;
            })();
            """);

        await NavigateAsync("/");
        var email = $"dp-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Double Pointer Test");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Double Pointer Test");
        await Page.WaitForFunctionAsync("() => window.__kahlaSubscribedCount >= 1");

        // Hold server 'messages' confirmations so Rapid A stays in-flight while Rapid B is sent
        await Page.EvaluateAsync("() => { window.__kahlaHoldMessages = true; }");

        var composer = Page.Locator("#chat-composer-input");
        await composer.FillAsync("Rapid A");
        await composer.PressAsync("Enter");
        await Expect(Page.Locator("[data-status='sending']")).ToHaveCountAsync(1);

        await composer.FillAsync("Rapid B");
        await composer.PressAsync("Enter");
        await Expect(Page.Locator("[data-status='sending']")).ToHaveCountAsync(2);

        var pushLengths = await Page.EvaluateAsync<int[]>(
            "() => window.__kahlaWsPushes.map(p => (p.commits || []).length)");
        Assert.HasCount(2, pushLengths, "Expected two separate push frames for Rapid A and Rapid B.");
        Assert.AreEqual(1, pushLengths[0], "First push should contain only Rapid A.");
        Assert.AreEqual(1, pushLengths[1], "Second push must contain only Rapid B (strict LastPushed).");

        await Page.EvaluateAsync("() => window.__kahlaReleaseMessages()");
        await Expect(Page.Locator("[data-offset='0']")).ToContainTextAsync("Rapid A");
        await Expect(Page.Locator("[data-offset='1']")).ToContainTextAsync("Rapid B");
        await Expect(Page.Locator("[data-outbox-id]")).ToHaveCountAsync(0);

        // Simulate tunnel drop while Tunnel C is in-flight -> must reset to 'pending' and auto-retry once on reconnect
        await Page.EvaluateAsync("() => { window.__kahlaHoldMessages = true; }");
        await composer.FillAsync("Tunnel C");
        await composer.PressAsync("Enter");
        await Expect(Page.Locator("[data-status='sending']")).ToHaveCountAsync(1);

        await Page.EvaluateAsync("() => window.__kahlaForceWsDrop()");
        await Expect(Page.Locator("[data-status='pending']")).ToHaveCountAsync(1);

        await Page.EvaluateAsync("() => window.__kahlaReleaseMessages()");
        await Expect(Page.Locator("[data-offset='2']")).ToContainTextAsync("Tunnel C", new() { Timeout = 10000 });
        await Expect(Page.Locator("[data-offset]")).ToHaveCountAsync(3);
        await Expect(Page.Locator("[data-outbox-id]")).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task ContactsTabHubDiscoverProfileCommonGroupsAndBlocksFlow()
    {
        // Register Bob via API and create a shared group with Alice later
        var bobHandler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
        using var bobClient = new HttpClient(bobHandler);
        bobClient.BaseAddress = Http.BaseAddress;
        var regPage = await bobClient.GetStringAsync("/Account/Register");
        var tokenMatch = Regex.Match(regPage, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(tokenMatch.Success);
        var bobUserName = $"ctbob-{Guid.NewGuid():N}"[..16];
        var bobEmail = $"{bobUserName}@aiursoft.com";
        var bobReg = await bobClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = bobEmail,
            ["Password"] = "Test-Password-123",
            ["ConfirmPassword"] = "Test-Password-123",
            ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, bobReg.StatusCode);
        await AcceptCurrentLegalTermsAsync(bobClient);
        var bobMe = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await bobClient.GetStringAsync("/api/session/me"))!;
        var bobId = bobMe["id"]!.ToString()!;
        await bobClient.PutAsJsonAsync("/api/session/preferences", new { bio = "Classic Kahla teammate" });

        // Bob creates a searchable public group
        var grpResp = await bobClient.PostAsJsonAsync("/api/threads/group", new
        {
            name = "Contacts Redesign Guild",
            allowDirectJoinWithoutInvitation = true,
            allowSearchByName = true,
            allowMemberSoftInvitation = true,
            allowMembersSendMessages = true,
            allowMembersEnlistAllMembers = true
        });
        grpResp.EnsureSuccessStatusCode();

        // Alice registers in browser
        await NavigateAsync("/");
        var aliceEmail = $"ctalice-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(aliceEmail);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        // Open Tab 2 (Contacts Hub)
        await Page.Locator("a.kahla-nav-link[data-route='contacts']").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/contacts$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("#btn-contacts-add-new")).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-contacts-new-group")).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-contacts-blocked")).ToBeVisibleAsync();
        await Expect(Page.Locator("#tab-contacts-people")).ToBeVisibleAsync();
        await Expect(Page.Locator("#tab-contacts-groups")).ToBeVisibleAsync();

        // Navigate to Discover, search Bob & public group, join group
        await Page.Locator("#btn-contacts-add-new").ClickAsync();
        await Expect(Page.Locator("#view-discover")).ToBeVisibleAsync();
        await Page.Locator("#discover-search-input").FillAsync("Contacts Redesign Guild");
        await Page.Locator("#discover-tab-groups").ClickAsync();
        var joinBtn = Page.Locator("#view-discover [data-discover-group-id] button:has-text('Join')").First;
        await Expect(joinBtn).ToBeVisibleAsync();
        await joinBtn.ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Contacts Redesign Guild");

        // Return to Contacts -> Groups tab shows the joined group
        await Page.Locator("a.kahla-nav-link[data-route='contacts']").ClickAsync();
        await Page.Locator("#tab-contacts-groups").ClickAsync();
        await Expect(Page.Locator(".contact-item", new() { HasTextString = "Contacts Redesign Guild" })).ToBeVisibleAsync();

        // Discover Bob -> open User Profile -> verify bio + Common Groups + Add Contact
        await Page.Locator("#btn-contacts-add-new").ClickAsync();
        await Page.Locator("#discover-search-input").FillAsync(bobUserName);
        var bobRow = Page.Locator($"[data-discover-user-id='{bobId}']");
        await Expect(bobRow).ToBeVisibleAsync();
        await bobRow.ClickAsync();

        await Expect(Page.Locator("#view-user-profile")).ToBeVisibleAsync();
        await Expect(Page.Locator("#view-user-profile")).ToContainTextAsync("Classic Kahla teammate");
        await Page.Locator("#btn-profile-common-groups").ClickAsync();
        await Expect(Page.Locator(".common-group-row", new() { HasTextString = "Contacts Redesign Guild" })).ToBeVisibleAsync();

        await Page.Locator("#btn-profile-toggle-contact").ClickAsync();
        await Expect(Page.Locator("#btn-profile-toggle-contact")).ToHaveTextAsync("Remove Contact");

        // Bob appears inside left Contacts Hub immediately
        await Page.Locator("#tab-contacts-people").ClickAsync();
        await Expect(Page.Locator($".contact-item[data-contact-user-id='{bobId}']")).ToBeVisibleAsync();

        // Block Bob -> disappears from Contacts, appears in Blocks -> Unblock
        await Page.Locator("#btn-profile-toggle-block").ClickAsync();
        await Expect(Page.Locator("#btn-profile-toggle-block")).ToHaveTextAsync("Unblock User");
        await Expect(Page.Locator($".contact-item[data-contact-user-id='{bobId}']")).ToHaveCountAsync(0);

        await Page.Locator("#btn-contacts-blocked").ClickAsync();
        await Expect(Page.Locator("#view-blocks")).ToBeVisibleAsync();
        var blockedRow = Page.Locator($"[data-blocked-user-id='{bobId}']");
        await Expect(blockedRow).ToBeVisibleAsync();
        await blockedRow.Locator("button:has-text('Unblock')").ClickAsync();
        await Expect(Page.Locator("#view-blocks")).ToContainTextAsync("No blocked users");

        // Mobile 390x844 check: /contacts shows full hub with bottom nav and NO back arrow; /discover opens full-screen
        await Page.SetViewportSizeAsync(390, 844);
        await Page.Locator("#btn-blocks-back").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/contacts$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("#btn-contacts-add-new")).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-contacts-new-group")).ToBeVisibleAsync();
        await Expect(Page.Locator("nav.bottom-nav")).ToBeVisibleAsync();
        var hasOverflow = await Page.EvaluateAsync<bool>(
            "() => document.documentElement.scrollWidth > document.documentElement.clientWidth");
        Assert.IsFalse(hasOverflow, "Mobile /contacts hub should have zero horizontal overflow.");

        await Page.Locator("#btn-contacts-add-new").ClickAsync();
        await Expect(Page.Locator("#view-discover")).ToBeVisibleAsync();
        await Page.Locator("#btn-discover-back").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/contacts$", RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public async Task IntuitiveGroupInvitationCardAndInviteLinkFlow()
    {
        async Task<(HttpClient Client, string UserId, string UserName, string Email)> RegisterApiUserAsync(string prefix)
        {
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
            var client = new HttpClient(handler);
            client.BaseAddress = Http.BaseAddress;
            var regPage = await client.GetStringAsync("/Account/Register");
            var tokenMatch = Regex.Match(regPage, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
            Assert.IsTrue(tokenMatch.Success);
            var userName = $"{prefix}-{Guid.NewGuid():N}"[..16];
            var email = $"{userName}@aiursoft.com";
            var reg = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Email"] = email,
                ["Password"] = "Test-Password-123",
                ["ConfirmPassword"] = "Test-Password-123",
                ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
            }));
            Assert.AreEqual(HttpStatusCode.Found, reg.StatusCode);
            await AcceptCurrentLegalTermsAsync(client);
            var me = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await client.GetStringAsync("/api/session/me"))!;
            return (client, me["id"]!.ToString()!, userName, email);
        }

        var (aliceClient, _, _, aliceEmail) = await RegisterApiUserAsync("inva");
        var (bobClient, bobId, _, bobEmail) = await RegisterApiUserAsync("invb");
        var (charlieClient, charlieId, charlieUserName, charlieEmail) = await RegisterApiUserAsync("invc");
        using var _a = aliceClient;
        using var _b = bobClient;
        using var _c = charlieClient;

        // Alice adds Bob as a contact; Charlie disables direct messages from non-contacts.
        Assert.IsTrue((await aliceClient.PostAsync($"/api/contacts/{bobId}", null)).IsSuccessStatusCode);
        Assert.IsTrue((await charlieClient.PutAsJsonAsync("/api/session/preferences", new { allowHardInvitation = false })).IsSuccessStatusCode);

        // Alice logs in through the browser and creates a private group.
        await NavigateAsync("/Account/Login");
        await Page.Locator("#EmailOrUserName").FillAsync(aliceEmail);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.Locator("button:has-text('New Group')").First.ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Weekend Hiking");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Weekend Hiking");
        await Expect(Page.Locator("#btn-empty-invite-people")).ToBeVisibleAsync();

        var groupUrl = Page.Url;
        var groupIdMatch = Regex.Match(groupUrl, @"/conversations/(\d+)");
        Assert.IsTrue(groupIdMatch.Success);
        var groupId = int.Parse(groupIdMatch.Groups[1].Value);

        // Open Invite People modal: Bob appears immediately under Your Contacts without searching.
        await Page.Locator("#btn-empty-invite-people").ClickAsync();
        await Expect(Page.Locator("#invite-people-modal")).ToBeVisibleAsync();
        var bodyText = await Page.Locator("#invite-people-modal").InnerTextAsync();
        Assert.IsFalse(bodyText.Contains("Soft Invite", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(bodyText.Contains("Stateless", StringComparison.OrdinalIgnoreCase));

        var bobInviteBtn = Page.Locator($"[data-invite-user-id='{bobId}']");
        await Expect(bobInviteBtn).ToBeVisibleAsync();
        await bobInviteBtn.ClickAsync();
        await Expect(Page.Locator("#invite-people-modal")).ToContainTextAsync("Invited");

        // Search Charlie (who restricts DMs) -> graceful Copy Invite Link fallback.
        await Page.Locator("#invite-people-search-input").FillAsync(charlieUserName);
        var charlieInviteBtn = Page.Locator($"[data-invite-user-id='{charlieId}']");
        await Expect(charlieInviteBtn).ToBeVisibleAsync();
        await charlieInviteBtn.ClickAsync();
        await Expect(Page.Locator($"[data-copy-invite-user-id='{charlieId}']")).ToBeVisibleAsync();
        await Page.Locator("#btn-invite-modal-close").ClickAsync();

        // Alice checks her DM with Bob: card shows Open Group (sent), NO Join Group button, NO forward button.
        var dmResp = await aliceClient.PostAsync($"/api/threads/direct/{bobId}", null);
        dmResp.EnsureSuccessStatusCode();
        var dmJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await dmResp.Content.ReadAsStringAsync())!;
        var dmId = Convert.ToInt32(dmJson.GetValueOrDefault("id") ?? dmJson.GetValueOrDefault("Id"));

        await Page.GotoAsync($"{Http.BaseAddress}app#/conversations/{dmId}");
        var aliceInviteCard = Page.Locator("[data-card-type='group-invitation']").First;
        await Expect(aliceInviteCard).ToBeVisibleAsync();
        await Expect(aliceInviteCard.Locator("[data-invite-state='sent']")).ToBeVisibleAsync();
        await Expect(aliceInviteCard.Locator("[data-invite-accept='true']")).ToHaveCountAsync(0);
        await Expect(Page.Locator(".bubble-row:has([data-card-type='group-invitation']) .side-forward-btn")).ToHaveCountAsync(0);

        // Bob logs in via a fresh context, sees Join Group card, joins, and sees Joined state afterward.
        var bobContext = await Context.Browser!.NewContextAsync();
        try
        {
            var bobPage = await bobContext.NewPageAsync();
            await bobPage.GotoAsync($"{Http.BaseAddress}Account/Login");
            await bobPage.Locator("#EmailOrUserName").FillAsync(bobEmail);
            await bobPage.Locator("#Password").FillAsync("Test-Password-123");
            await bobPage.Locator("main button[type=submit]").ClickAsync();
            await Expect(bobPage).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
            await AcceptLegalGateIfVisibleAsync(bobPage);

            await bobPage.GotoAsync($"{Http.BaseAddress}app#/conversations/{dmId}");
            var bobCard = bobPage.Locator("[data-card-type='group-invitation']").First;
            await Expect(bobCard).ToBeVisibleAsync();
            await Expect(bobCard).ToContainTextAsync("Weekend Hiking");
            await Expect(bobCard).ToContainTextAsync("Invited by");
            var joinBtn = bobCard.Locator("[data-invite-accept='true']");
            await Expect(joinBtn).ToHaveTextAsync("Join Group");
            await joinBtn.ClickAsync();
            await Expect(bobPage.Locator("#active-thread-name")).ToHaveTextAsync("Weekend Hiking");

            await bobPage.GotoAsync($"{Http.BaseAddress}app#/conversations/{dmId}");
            await Expect(bobPage.Locator("[data-card-type='group-invitation'] [data-invite-state='joined']").First).ToBeVisibleAsync();
        }
        finally
        {
            await bobContext.CloseAsync();
        }

        // Charlie uses a clickable /app/invite?token=... link to join without DMs.
        var charlieInviteResp = await aliceClient.PostAsJsonAsync($"/api/threads/{groupId}/soft-invite", new { invitedUserId = charlieId });
        charlieInviteResp.EnsureSuccessStatusCode();
        var charlieInviteJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await charlieInviteResp.Content.ReadAsStringAsync())!;
        var charlieToken = (charlieInviteJson.GetValueOrDefault("token") ?? charlieInviteJson.GetValueOrDefault("Token"))!.ToString()!;

        var charlieContext = await Context.Browser!.NewContextAsync();
        try
        {
            var charliePage = await charlieContext.NewPageAsync();
            await charliePage.GotoAsync($"{Http.BaseAddress}Account/Login");
            await charliePage.Locator("#EmailOrUserName").FillAsync(charlieEmail);
            await charliePage.Locator("#Password").FillAsync("Test-Password-123");
            await charliePage.Locator("main button[type=submit]").ClickAsync();
            await Expect(charliePage).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
            await AcceptLegalGateIfVisibleAsync(charliePage);

            await charliePage.GotoAsync($"{Http.BaseAddress}app/invite?token={Uri.EscapeDataString(charlieToken)}");
            await Expect(charliePage.Locator("#invite-landing-card")).ToBeVisibleAsync();
            await Expect(charliePage.Locator("#invite-landing-card")).ToContainTextAsync("Weekend Hiking");
            await charliePage.Locator("#btn-invite-landing-join").ClickAsync();
            await Expect(charliePage.Locator("#active-thread-name")).ToHaveTextAsync("Weekend Hiking");
        }
        finally
        {
            await charlieContext.CloseAsync();
        }
    }

    [TestMethod]
    public async Task WeakNetworkZombieHeartbeatAndLargeCatchUpGapFlow()
    {
        // Part A: Zombie WebSocket heartbeat timeout & auto-reconnect + SW bypass check
        await Page.AddInitScriptAsync("""
            (() => {
              window.__kahlaWsHeartbeatMs = { pingIntervalMs: 350, pongTimeoutMs: 450 };
              window.__kahlaDropPong = false;
              window.__kahlaWsConnectCount = 0;
              const OriginalWebSocket = window.WebSocket;
              const nativeOnMessage = Object.getOwnPropertyDescriptor(OriginalWebSocket.prototype, 'onmessage');

              class HeartbeatTestWebSocket extends OriginalWebSocket {
                constructor(url, protocols) {
                  super(url, protocols);
                  if (typeof url === 'string' && url.includes('/api/ws')) {
                    window.__kahlaWsConnectCount++;
                    const socket = this;
                    socket.__origOnMessage = null;
                    Object.defineProperty(socket, 'onmessage', {
                      configurable: true,
                      get() {
                        return socket.__origOnMessage;
                      },
                      set(fn) {
                        socket.__origOnMessage = fn;
                        nativeOnMessage.set.call(socket, (event) => {
                          if (window.__kahlaDropPong && typeof event.data === 'string') {
                            try {
                              const parsed = JSON.parse(event.data);
                              if (parsed.type === 'pong') {
                                return;
                              }
                            } catch {}
                          }
                          if (typeof fn === 'function') {
                            fn(event);
                          }
                        });
                      }
                    });
                  }
                }
              }

              window.WebSocket = HeartbeatTestWebSocket;
            })();
            """);

        // Register Alice via API so she can blast 95 + 230 messages into a shared group
        var aliceHandler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
        using var aliceClient = new HttpClient(aliceHandler);
        aliceClient.BaseAddress = Http.BaseAddress;
        var regPage = await aliceClient.GetStringAsync("/Account/Register");
        var tokenMatch = Regex.Match(regPage, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(tokenMatch.Success);
        var aliceEmail = $"wn-a-{Guid.NewGuid():N}"[..16] + "@aiursoft.com";
        var aliceReg = await aliceClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = aliceEmail,
            ["Password"] = "Test-Password-123",
            ["ConfirmPassword"] = "Test-Password-123",
            ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, aliceReg.StatusCode);
        await AcceptCurrentLegalTermsAsync(aliceClient);

        var grpResp = await aliceClient.PostAsJsonAsync("/api/threads/group", new
        {
            name = "Tunnel Gap Guild",
            allowDirectJoinWithoutInvitation = true,
            allowSearchByName = true,
            allowMemberSoftInvitation = true,
            allowMembersSendMessages = true,
            allowMembersEnlistAllMembers = true
        });
        grpResp.EnsureSuccessStatusCode();
        var grpJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await grpResp.Content.ReadAsStringAsync())!;
        var groupId = Convert.ToInt32(grpJson.GetValueOrDefault("id") ?? grpJson.GetValueOrDefault("Id"));

        // Alice sends 95 messages (Msg 0..94) before Bob opens the group
        async Task SendBatchAsync(HttpClient sender, int startIndex, int count)
        {
            var remaining = count;
            var cursor = startIndex;
            while (remaining > 0)
            {
                var batchSize = Math.Min(50, remaining);
                var commits = Enumerable.Range(cursor, batchSize).Select(i => new
                {
                    content = JsonConvert.SerializeObject(new
                    {
                        version = 2,
                        preview = $"Msg {i}",
                        segments = new object[] { new { type = "text", content = $"Msg {i}" } }
                    }),
                    preview = $"Msg {i}"
                }).ToArray();
                var sendResp = await sender.PostAsJsonAsync($"/api/messages/{groupId}", new { commits });
                sendResp.EnsureSuccessStatusCode();
                cursor += batchSize;
                remaining -= batchSize;
            }
        }

        // Bob registers in the browser (starts on /app#/conversations)
        await NavigateAsync("/");
        var bobEmail = $"wn-b-{Guid.NewGuid():N}"[..16] + "@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(bobEmail);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.WaitForFunctionAsync("() => window.__kahlaWsConnectCount >= 1");

        // Trigger silent zombie socket (drop pong frames) -> client must detect timeout and reconnect automatically
        var initialConnects = await Page.EvaluateAsync<int>("() => window.__kahlaWsConnectCount");
        await Page.EvaluateAsync("() => { window.__kahlaDropPong = true; }");
        await Page.WaitForFunctionAsync($"() => window.__kahlaWsConnectCount >= {initialConnects + 1}", new PageWaitForFunctionOptions { Timeout = 10000 });
        await Page.EvaluateAsync("() => { window.__kahlaDropPong = false; }");
        await Expect(Page.Locator("#kahla-conn-status")).ToHaveAttributeAsync("data-state", "connected");

        // Fetch Bob's userId and issue a valid soft-invite token before Bob joins (so /app/invite returns HTTP 200)
        var bobId = await Page.EvaluateAsync<string>("async () => (await (await fetch('/api/session/me')).json()).id");
        var bobInviteResp = await aliceClient.PostAsJsonAsync($"/api/threads/{groupId}/soft-invite", new { invitedUserId = bobId });
        bobInviteResp.EnsureSuccessStatusCode();
        var bobInviteJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await bobInviteResp.Content.ReadAsStringAsync())!;
        var bobInviteToken = (bobInviteJson.GetValueOrDefault("token") ?? bobInviteJson.GetValueOrDefault("Token"))!.ToString()!;

        // Join the group via browser fetch using Bob's cookie session
        await Page.EvaluateAsync($"async () => {{ await fetch('/api/threads/{groupId}/join', {{ method: 'POST' }}); }}");

        // Seed 5 messages so Bob has pulledOffset = 5 cached in IndexedDB
        await SendBatchAsync(aliceClient, 0, 5);
        await Page.GotoAsync($"{Http.BaseAddress}app#/conversations/{groupId}");
        await Expect(Page.Locator("[data-offset='4']")).ToContainTextAsync("Msg 4", new() { Timeout = 10000 });

        // Gap = 95 (> 80 page size, <= 200): must contiguously catch up Msg 5..99 with zero black hole
        await Page.GotoAsync($"{Http.BaseAddress}app#/contacts");
        await SendBatchAsync(aliceClient, 5, 95);
        await Page.GotoAsync($"{Http.BaseAddress}app#/conversations/{groupId}");
        await Expect(Page.Locator("[data-offset='99']")).ToContainTextAsync("Msg 99", new() { Timeout = 10000 });
        await Expect(Page.Locator("[data-offset='85']")).ToContainTextAsync("Msg 85", new() { Timeout = 10000 });

        // Gap = 230 (> 200): must jump cleanly to tail (Msg 250..329) and load contiguous older page (Msg 200..249)
        await Page.GotoAsync($"{Http.BaseAddress}app#/contacts");
        await SendBatchAsync(aliceClient, 100, 230);
        await Page.GotoAsync($"{Http.BaseAddress}app#/conversations/{groupId}");
        await Expect(Page.Locator("[data-offset='329']")).ToContainTextAsync("Msg 329", new() { Timeout = 10000 });
        await Page.Locator("button:has-text('Load earlier messages')").ClickAsync();
        await Expect(Page.Locator("[data-offset='249']")).ToContainTextAsync("Msg 249", new() { Timeout = 10000 });

        // Verify /app/invite?token=... bypasses SW shell interception cleanly
        await NavigateAsync($"/app/invite?token={Uri.EscapeDataString(bobInviteToken)}");
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/invite\\?token=", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("#invite-landing-card")).ToBeVisibleAsync();
        await Expect(Page.Locator("#invite-landing-card")).ToContainTextAsync("Tunnel Gap Guild");
    }

    [TestMethod]
    public async Task AppLocalizationSwitchToChineseAndBackFlow()
    {
        var email = $"i18n-{Guid.NewGuid():N}@aiursoft.com";
        await NavigateAsync("/Account/Register");
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        var initialLang = await Page.EvaluateAsync<string>("() => document.documentElement.lang");
        Assert.AreEqual("en-US", initialLang);

        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='settings']").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/settings$", RegexOptions.IgnoreCase));

        var langSelect = Page.Locator("#settings-language-select");
        await Expect(langSelect).ToBeVisibleAsync();
        var optionCount = await langSelect.Locator("option").CountAsync();
        Assert.AreEqual(29, optionCount);
        await Expect(langSelect).ToHaveValueAsync("en-US");

        // Switch to Simplified Chinese via /Culture/Set and verify live #loc-data rendering across views
        await langSelect.SelectOptionAsync("zh-CN");
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/settings$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("lang", "zh-CN");
        await Expect(Page.Locator("#view-settings .kahla-topbar-title")).ToHaveTextAsync("高级设置");
        await Expect(Page.Locator("#view-settings")).ToContainTextAsync("通用");
        await Expect(Page.Locator("#view-settings")).ToContainTextAsync("语言");
        await Expect(Page.Locator("#view-settings")).ToContainTextAsync("隐私");
        await Expect(Page.Locator("#view-settings")).ToContainTextAsync("通知");
        await Expect(Page.Locator("a.kahla-nav-link[data-route='contacts'] .nav-label")).ToHaveTextAsync("联系人");
        await Expect(Page.Locator("a.kahla-nav-link[data-route='me'] .nav-label")).ToHaveTextAsync("我");

        // Conversations welcome view
        await Page.Locator("a.kahla-nav-link[data-route='conversations']").ClickAsync();
        await Expect(Page.Locator(".welcome-title")).ToContainTextAsync("欢迎回来");

        // About view
        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='about']").ClickAsync();
        await Expect(Page.Locator("#view-about .kahla-topbar-title")).ToHaveTextAsync("关于 Kahla");

        // Switch back to en-US and verify English restores cleanly
        await Page.Locator("a[data-route='settings']").ClickAsync();
        await Page.Locator("#settings-language-select").SelectOptionAsync("en-US");
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/settings$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("lang", "en-US");
        await Expect(Page.Locator("#view-settings .kahla-topbar-title")).ToHaveTextAsync("Advanced Settings");
        await Expect(Page.Locator("a.kahla-nav-link[data-route='contacts'] .nav-label")).ToHaveTextAsync("Contacts");
        await Expect(Page.Locator("a.kahla-nav-link[data-route='me'] .nav-label")).ToHaveTextAsync("Me");
    }

    [TestMethod]
    public async Task DirectAndGroupMemberProfileNavigationAndShareExcludesSelfDmFlow()
    {
        async Task<(HttpClient Client, string Id, string UserName, string Email)> RegisterApiUserAsync(string prefix)
        {
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
            var client = new HttpClient(handler) { BaseAddress = Http.BaseAddress };
            var regPage = await client.GetStringAsync("/Account/Register");
            var tokenMatch = Regex.Match(regPage, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
            Assert.IsTrue(tokenMatch.Success);
            var userName = $"{prefix}-{Guid.NewGuid():N}"[..16];
            var email = $"{userName}@aiursoft.com";
            var reg = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Email"] = email,
                ["Password"] = "Test-Password-123",
                ["ConfirmPassword"] = "Test-Password-123",
                ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
            }));
            Assert.AreEqual(HttpStatusCode.Found, reg.StatusCode);
            await AcceptCurrentLegalTermsAsync(client);
            var me = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await client.GetStringAsync("/api/session/me"))!;
            return (client, me["id"]!.ToString()!, userName, email);
        }

        var (aliceClient, aliceId, _, aliceEmail) = await RegisterApiUserAsync("uxa");
        var (bobClient, bobId, _, bobEmail) = await RegisterApiUserAsync("uxb");
        using var _a = aliceClient;
        using var _b = bobClient;

        // Create DM between Alice & Bob (Bob is NOT yet Alice's contact) + a shared group
        var dmResp = await aliceClient.PostAsync($"/api/threads/direct/{bobId}", null);
        dmResp.EnsureSuccessStatusCode();
        var dmJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await dmResp.Content.ReadAsStringAsync())!;
        var dmId = Convert.ToInt32(dmJson.GetValueOrDefault("id") ?? dmJson.GetValueOrDefault("Id"));

        var grpResp = await bobClient.PostAsJsonAsync("/api/threads/group", new
        {
            name = "Profile Nav Squad",
            allowDirectJoinWithoutInvitation = true,
            allowSearchByName = true,
            allowMemberSoftInvitation = true,
            allowMembersSendMessages = true,
            allowMembersEnlistAllMembers = true
        });
        grpResp.EnsureSuccessStatusCode();
        var grpJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await grpResp.Content.ReadAsStringAsync())!;
        var grpId = Convert.ToInt32(grpJson.GetValueOrDefault("id") ?? grpJson.GetValueOrDefault("Id"));
        (await aliceClient.PostAsync($"/api/threads/{grpId}/join", null)).EnsureSuccessStatusCode();

        // Bob sends one message in both the DM and the group via a separate browser context
        var bobContext = await Context.Browser!.NewContextAsync();
        try
        {
            var bobPage = await bobContext.NewPageAsync();
            await bobPage.GotoAsync($"{Http.BaseAddress}Account/Login");
            await bobPage.Locator("#EmailOrUserName").FillAsync(bobEmail);
            await bobPage.Locator("#Password").FillAsync("Test-Password-123");
            await bobPage.Locator("main button[type=submit]").ClickAsync();
            await Expect(bobPage).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
            await AcceptLegalGateIfVisibleAsync(bobPage);

            await bobPage.GotoAsync($"{Http.BaseAddress}app#/conversations/{dmId}");
            await bobPage.Locator("#chat-composer-input").FillAsync("Hello from Bob in DM");
            await bobPage.Locator("#chat-send-btn").ClickAsync();
            await Expect(bobPage.Locator("[data-offset='0']")).ToContainTextAsync("Hello from Bob in DM");

            await bobPage.GotoAsync($"{Http.BaseAddress}app#/conversations/{grpId}");
            await bobPage.Locator("#chat-composer-input").FillAsync("Hello from Bob in Group");
            await bobPage.Locator("#chat-send-btn").ClickAsync();
            await Expect(bobPage.Locator("[data-offset='0']")).ToContainTextAsync("Hello from Bob in Group");
        }
        finally
        {
            await bobContext.CloseAsync();
        }

        // Alice signs in and opens the DM with Bob
        await NavigateAsync("/Account/Login");
        await Page.Locator("#EmailOrUserName").FillAsync(aliceEmail);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.GotoAsync($"{Http.BaseAddress}app#/conversations/{dmId}");
        await Expect(Page.Locator("[data-offset='0']")).ToContainTextAsync("Hello from Bob in DM");

        // 1. Open Conversation Info drawer -> verify NO misleading Card button, click Bob's member row -> Profile -> Add Contact
        await Page.Locator("#btn-thread-menu").ClickAsync();
        await Page.Locator("#btn-thread-info").ClickAsync();
        await Expect(Page.Locator("kahla-thread-drawer .drawer")).ToBeVisibleAsync();
        await Expect(Page.Locator("kahla-thread-drawer button:has-text('Card')")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#btn-drawer-direct-profile")).ToBeVisibleAsync();

        var bobMemberBtn = Page.Locator($"kahla-thread-drawer [data-member-user-id='{bobId}']");
        await Expect(bobMemberBtn).ToBeVisibleAsync();
        await bobMemberBtn.ClickAsync();

        await Expect(Page.Locator("#view-user-profile")).ToBeVisibleAsync();
        await Expect(Page).ToHaveURLAsync(new Regex($"/app#/user/{Regex.Escape(bobId)}$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator("#btn-profile-toggle-contact")).ToHaveTextAsync("Add Contact");
        await Page.Locator("#btn-profile-toggle-contact").ClickAsync();
        await Expect(Page.Locator("#btn-profile-toggle-contact")).ToHaveTextAsync("Remove Contact");

        // 2. Share Contact modal on Bob's profile MUST exclude Bob's own DM thread and include the shared group
        await Page.Locator("#btn-profile-share").ClickAsync();
        await Expect(Page.Locator("#profile-share-modal")).ToBeVisibleAsync();
        await Expect(Page.Locator("#profile-share-modal")).ToContainTextAsync("with...");
        await Expect(Page.Locator($"#profile-share-modal [data-share-thread-id='{dmId}']")).ToHaveCountAsync(0);
        await Expect(Page.Locator($"#profile-share-modal [data-share-thread-id='{grpId}']")).ToBeVisibleAsync();
        await Page.Locator("#profile-share-modal button:has-text('×')").ClickAsync();
        await Expect(Page.Locator("#profile-share-modal")).ToBeHiddenAsync();

        // 3. Back returns to DM; clicking DM Hero card in drawer also opens Bob's profile
        await Page.Locator("#btn-profile-back").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex($"/app#/conversations/{dmId}$", RegexOptions.IgnoreCase));
        await Page.Locator("#btn-thread-menu").ClickAsync();
        await Page.Locator("#btn-thread-info").ClickAsync();
        await Page.Locator("#btn-drawer-direct-profile").ClickAsync();
        await Expect(Page.Locator("#view-user-profile")).ToBeVisibleAsync();

        // 4. In DM, clicking Bob's message avatar opens Bob's profile directly
        await Page.Locator("#btn-profile-back").ClickAsync();
        await Expect(Page.Locator("[data-offset='0'] .avatar-btn")).ToBeVisibleAsync();
        await Page.Locator("[data-offset='0'] .avatar-btn").ClickAsync();
        await Expect(Page.Locator("#view-user-profile")).ToBeVisibleAsync();

        // 5. In Group chat, clicking Bob's message avatar opens popup with "View Profile" first -> navigates to Bob's profile
        await Page.GotoAsync($"{Http.BaseAddress}app#/conversations/{grpId}");
        await Expect(Page.Locator("[data-offset='0']")).ToContainTextAsync("Hello from Bob in Group");
        await Page.Locator("[data-offset='0'] .avatar-btn").ClickAsync();
        var avatarMenu = Page.Locator("[data-offset='0'] .avatar-menu");
        await Expect(avatarMenu).ToBeVisibleAsync();
        var viewProfileItem = avatarMenu.Locator("[data-avatar-action='profile']");
        await Expect(viewProfileItem).ToHaveTextAsync("View Profile");
        await viewProfileItem.ClickAsync();
        await Expect(Page.Locator("#view-user-profile")).ToBeVisibleAsync();
        Assert.AreNotEqual(aliceId, bobId);
    }

    [TestMethod]
    public async Task LocalLoginGrantsAccessToProtectedPage()
    {
        await SignInThroughBrowserAsync();
        await NavigateAsync("/Manage/Index");
        await Expect(Page).ToHaveURLAsync(new Regex("/Manage/Index$", RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public async Task ImageUploadWritesDimensionsAndZeroLayoutShiftAcrossLoadPhasesFlow()
    {
        await NavigateAsync("/");
        var email = $"cls-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Zero CLS Media Room");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Zero CLS Media Room");

        static byte[] MakePng(int w, int h, SKColor color)
        {
            using var bmp = new SKBitmap(w, h);
            bmp.Erase(color);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        // Upload a 640x360 landscape photo (offset 0) and a 360x720 tall portrait photo (offset 1)
        await Page.Locator("#chat-file-input").SetInputFilesAsync(new FilePayload
        {
            Name = "landscape.png",
            MimeType = "image/png",
            Buffer = MakePng(640, 360, SKColors.SteelBlue)
        });
        var landscapeBtn = Page.Locator("[data-offset='0'] .image-btn");
        await Expect(landscapeBtn).ToBeVisibleAsync();
        await Expect(landscapeBtn).ToHaveAttributeAsync("data-img-width", "640");
        await Expect(landscapeBtn).ToHaveAttributeAsync("data-img-height", "360");
        await Expect(landscapeBtn).ToHaveAttributeAsync("data-explicit-size", "true");
        await Expect(Page.Locator("[data-offset='0'] img.seg-image.loaded")).ToBeVisibleAsync();

        await Page.Locator("#chat-file-input").SetInputFilesAsync(new FilePayload
        {
            Name = "portrait.png",
            MimeType = "image/png",
            Buffer = MakePng(360, 720, SKColors.Crimson)
        });
        var portraitBtn = Page.Locator("[data-offset='1'] .image-btn");
        await Expect(portraitBtn).ToBeVisibleAsync();
        await Expect(portraitBtn).ToHaveAttributeAsync("data-img-width", "360");
        await Expect(portraitBtn).ToHaveAttributeAsync("data-img-height", "720");
        await Expect(Page.Locator("[data-offset='1'] img.seg-image.loaded")).ToBeVisibleAsync();

        // Send a text anchor message underneath both images
        await Page.Locator("#chat-composer-input").FillAsync("Message anchored below images");
        await Page.Locator("#chat-composer-input").PressAsync("Enter");
        await Expect(Page.Locator("[data-offset='2']")).ToContainTextAsync("Message anchored below images");

        // Verify desktop AND 390px mobile zero-CLS across all 3 loading phases:
        // Phase 1: waiting for sign-download (skeleton only, no <img>)
        // Phase 2: signed URL ready, image download stalled (<img> downloading, skeleton visible)
        // Phase 3: image decoded & loaded (.seg-image.loaded)
        foreach (var (vw, vh, label) in new[] { (1280, 800, "desktop"), (390, 844, "mobile-390") })
        {
            await Page.SetViewportSizeAsync(vw, vh);

            var releaseSign = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseImages = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            await Page.RouteAsync("**/api/storage/threads/*/sign-download", async route =>
            {
                await releaseSign.Task;
                await route.ContinueAsync();
            });
            await Page.RouteAsync("**/download-private/**", async route =>
            {
                await releaseImages.Task;
                await route.ContinueAsync();
            });

            try
            {
                await Page.ReloadAsync();
                await Expect(Page.Locator("[data-offset='2']")).ToContainTextAsync("Message anchored below images");
                await Expect(landscapeBtn).ToBeVisibleAsync();
                await Expect(portraitBtn).ToBeVisibleAsync();
                await Expect(Page.Locator("[data-offset='0'] img.seg-image")).ToHaveCountAsync(0);

                // Phase 1 measurements (before signed URLs arrive)
                var p1Land = await landscapeBtn.BoundingBoxAsync();
                var p1Port = await portraitBtn.BoundingBoxAsync();
                var p1Text = await Page.Locator("[data-offset='2'] .bubble-card").BoundingBoxAsync();
                Assert.IsNotNull(p1Land);
                Assert.IsNotNull(p1Port);
                Assert.IsNotNull(p1Text);
                Assert.IsTrue(p1Land.Width > 100 && p1Land.Height > 80, $"[{label}] Landscape skeleton collapsed: {p1Land.Width}x{p1Land.Height}");
                Assert.IsTrue(Math.Abs(p1Port.Width - 160) <= 2 && Math.Abs(p1Port.Height - 320) <= 2,
                    $"[{label}] Portrait box expected ~160x320, got {p1Port.Width}x{p1Port.Height}");

                // Phase 2: release signing, keep image binary stalled
                releaseSign.TrySetResult();
                await Expect(Page.Locator("[data-offset='0'] img.seg-image")).ToHaveCountAsync(1);
                await Expect(Page.Locator("[data-offset='1'] img.seg-image")).ToHaveCountAsync(1);
                var p2Land = await landscapeBtn.BoundingBoxAsync();
                var p2Port = await portraitBtn.BoundingBoxAsync();
                var p2Text = await Page.Locator("[data-offset='2'] .bubble-card").BoundingBoxAsync();
                Assert.IsNotNull(p2Land);
                Assert.IsNotNull(p2Port);
                Assert.IsNotNull(p2Text);
                Assert.IsTrue(Math.Abs(p2Land.Width - p1Land.Width) <= 0.5 && Math.Abs(p2Land.Height - p1Land.Height) <= 0.5,
                    $"[{label}] Landscape shifted between Phase 1 and Phase 2: {p1Land.Width}x{p1Land.Height} -> {p2Land.Width}x{p2Land.Height}");
                Assert.IsTrue(Math.Abs(p2Port.Width - p1Port.Width) <= 0.5 && Math.Abs(p2Port.Height - p1Port.Height) <= 0.5,
                    $"[{label}] Portrait shifted between Phase 1 and Phase 2: {p1Port.Width}x{p1Port.Height} -> {p2Port.Width}x{p2Port.Height}");
                Assert.IsTrue(Math.Abs(p2Text.Y - p1Text.Y) <= 0.5,
                    $"[{label}] Text bubble below images shifted between Phase 1 and Phase 2: Y {p1Text.Y} -> {p2Text.Y}");

                // Phase 3: release image downloads and wait for decode + fade-in
                releaseImages.TrySetResult();
                await Expect(Page.Locator("[data-offset='0'] img.seg-image.loaded")).ToBeVisibleAsync();
                await Expect(Page.Locator("[data-offset='1'] img.seg-image.loaded")).ToBeVisibleAsync();
                var p3Land = await landscapeBtn.BoundingBoxAsync();
                var p3Port = await portraitBtn.BoundingBoxAsync();
                var p3Text = await Page.Locator("[data-offset='2'] .bubble-card").BoundingBoxAsync();
                Assert.IsNotNull(p3Land);
                Assert.IsNotNull(p3Port);
                Assert.IsNotNull(p3Text);
                Assert.IsTrue(Math.Abs(p3Land.Width - p1Land.Width) <= 0.5 && Math.Abs(p3Land.Height - p1Land.Height) <= 0.5,
                    $"[{label}] Landscape shifted after image loaded: {p1Land.Width}x{p1Land.Height} -> {p3Land.Width}x{p3Land.Height}");
                Assert.IsTrue(Math.Abs(p3Port.Width - p1Port.Width) <= 0.5 && Math.Abs(p3Port.Height - p1Port.Height) <= 0.5,
                    $"[{label}] Portrait shifted after image loaded: {p1Port.Width}x{p1Port.Height} -> {p3Port.Width}x{p3Port.Height}");
                Assert.IsTrue(Math.Abs(p3Text.Y - p1Text.Y) <= 0.5,
                    $"[{label}] Text bubble below images shifted after images loaded: Y {p1Text.Y} -> {p3Text.Y}");

                var hasOverflow = await Page.EvaluateAsync<bool>(
                    "() => document.documentElement.scrollWidth > document.documentElement.clientWidth");
                Assert.IsFalse(hasOverflow, $"[{label}] Unexpected horizontal overflow with sized images.");
            }
            finally
            {
                releaseSign.TrySetResult();
                releaseImages.TrySetResult();
                await Page.UnrouteAsync("**/api/storage/threads/*/sign-download");
                await Page.UnrouteAsync("**/download-private/**");
            }
        }
    }

    [TestMethod]
    public async Task SendButtonAndTouchTapKeepComposerFocusedWithoutBlurFlow()
    {
        await using var mobileContext = await Context.Browser!.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = Http.BaseAddress!.ToString(),
            HasTouch = true,
            IsMobile = true,
            ViewportSize = new ViewportSize { Width = 390, Height = 460 }
        });
        var mobilePage = await mobileContext.NewPageAsync();
        await mobilePage.GotoAsync("/");

        var email = $"kbd-{Guid.NewGuid():N}@aiursoft.com";
        await mobilePage.Locator("a[href*='/Account/Register']").ClickAsync();
        await mobilePage.Locator("#Email").FillAsync(email);
        await mobilePage.Locator("#Password").FillAsync("Test-Password-123");
        await mobilePage.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await mobilePage.Locator("main button[type=submit]").ClickAsync();
        await Expect(mobilePage).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(mobilePage);

        await mobilePage.Locator("#btn-new-group").TapAsync();
        await mobilePage.Locator("#new-group-name-input").FillAsync("Keep Keyboard Open");
        await mobilePage.Locator("#btn-create-group-submit").TapAsync();
        await Expect(mobilePage.Locator("#active-thread-name")).ToHaveTextAsync("Keep Keyboard Open");

        var composer = mobilePage.Locator("#chat-composer-input");
        var sendBtn = mobilePage.Locator("#chat-send-btn");

        await composer.TapAsync();
        await composer.EvaluateAsync("""
            el => {
                window.__composerBlurs = 0;
                el.addEventListener('blur', () => { window.__composerBlurs++; });
            }
            """);

        // 1. Touch tap Send button while focused: message sends, composer never blurs, keyboard stays open
        await mobilePage.Keyboard.TypeAsync("First mobile tap message");
        await Expect(sendBtn).ToBeVisibleAsync();
        await sendBtn.TapAsync();
        await Expect(mobilePage.Locator("[data-offset='0']")).ToContainTextAsync("First mobile tap message");
        await Expect(composer).ToHaveValueAsync(string.Empty);
        Assert.AreEqual("chat-composer-input", await mobilePage.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"),
            "Composer lost focus after touch-tapping Send.");
        Assert.AreEqual(0, await mobilePage.EvaluateAsync<int>("() => window.__composerBlurs"),
            "Composer fired a blur event when touch-tapping Send, which would dismiss the mobile soft keyboard.");

        // 2. Immediately type a second message without re-tapping the textarea, and tap Send again
        await mobilePage.Keyboard.TypeAsync("Second rapid message");
        await Expect(sendBtn).ToBeVisibleAsync();
        await sendBtn.TapAsync();
        await Expect(mobilePage.Locator("[data-offset='1']")).ToContainTextAsync("Second rapid message");
        await Expect(composer).ToHaveValueAsync(string.Empty);
        Assert.AreEqual("chat-composer-input", await mobilePage.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"),
            "Composer lost focus after second consecutive touch-tap Send.");
        Assert.AreEqual(0, await mobilePage.EvaluateAsync<int>("() => window.__composerBlurs"),
            "Composer blurred during rapid consecutive touch-tap sends.");

        // 3. Pressing Enter key while focused also keeps focus with zero blurs
        await mobilePage.Keyboard.TypeAsync("Third enter key message");
        await mobilePage.Keyboard.PressAsync("Enter");
        await Expect(mobilePage.Locator("[data-offset='2']")).ToContainTextAsync("Third enter key message");
        Assert.AreEqual("chat-composer-input", await mobilePage.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));
        Assert.AreEqual(0, await mobilePage.EvaluateAsync<int>("() => window.__composerBlurs"));

        // 4. Click Send when Enter-to-send is disabled (button stays mounted & disables) keeps focus too
        var prefStatus = await mobilePage.EvaluateAsync<int>("""
            async () => {
                const r = await fetch('/api/session/preferences', {
                    method: 'PUT',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ enableEnterToSendMessage: false })
                });
                return r.status;
            }
            """);
        Assert.IsTrue(prefStatus is >= 200 and < 300, $"Unexpected preferences HTTP status: {prefStatus}");
        await mobilePage.ReloadAsync();
        await Expect(mobilePage.Locator("#active-thread-name")).ToHaveTextAsync("Keep Keyboard Open");
        await Expect(composer).ToHaveAttributeAsync("enterkeyhint", "enter");
        await Expect(sendBtn).ToBeVisibleAsync();

        await composer.ClickAsync();
        await composer.EvaluateAsync("""
            el => {
                window.__composerBlurs = 0;
                el.addEventListener('blur', () => { window.__composerBlurs++; });
            }
            """);
        await mobilePage.Keyboard.TypeAsync("Fourth button-only mode message");
        await sendBtn.ClickAsync();
        await Expect(mobilePage.Locator("[data-offset='3']")).ToContainTextAsync("Fourth button-only mode message");
        await Expect(sendBtn).ToBeDisabledAsync();
        Assert.AreEqual("chat-composer-input", await mobilePage.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"),
            "Composer lost focus when Send button stayed mounted and transitioned to disabled.");
        Assert.AreEqual(0, await mobilePage.EvaluateAsync<int>("() => window.__composerBlurs"),
            "Composer blurred when clicking Send in Enter=newline mode.");

        // 5. If user explicitly dismissed the keyboard (blurred composer) before tapping Send, do not force-reopen it
        await mobilePage.Keyboard.TypeAsync("Fifth blurred send");
        await composer.EvaluateAsync("el => el.blur()");
        Assert.AreNotEqual("chat-composer-input", await mobilePage.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));
        await sendBtn.TapAsync();
        await Expect(mobilePage.Locator("[data-offset='4']")).ToContainTextAsync("Fifth blurred send");
        Assert.AreNotEqual("chat-composer-input", await mobilePage.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"),
            "Tapping Send when the keyboard was already closed should not unexpectedly re-focus the composer.");
    }

    [TestMethod]
    public async Task ClassicKahlaExpressivePunctuationAndSingleEmojiRenderGiantWithoutBubbleFlow()
    {
        await NavigateAsync("/");
        var email = $"egg-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Classic Easter Egg");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Classic Easter Egg");

        var composer = Page.Locator("#chat-composer-input");
        var cases = new (string Text, bool ExpectGiant)[]
        {
            ("😀", true),
            ("♥", true),
            ("……", true),
            ("啥…", true),
            ("啥……", true),
            ("……啊", true),
            ("草。", true),
            ("——", true),
            ("啊——", true),
            ("£5", true),
            ("€5", true),
            ("5℃", true),
            ("好的", false),
            ("ok", false),
            ("はい", false),
            ("£50", false),
            ("正常聊天……", false)
        };

        for (var i = 0; i < cases.Length; i++)
        {
            var (text, expectGiant) = cases[i];
            await composer.FillAsync(text);
            await composer.PressAsync("Enter");

            var bubbleCard = Page.Locator($"[data-offset='{i}'] .bubble-card");
            var segText = Page.Locator($"[data-offset='{i}'] .seg-text");
            await Expect(segText).ToHaveTextAsync(text);

            if (expectGiant)
            {
                await Expect(bubbleCard).ToHaveClassAsync(new Regex(@"\bsingle-emoji\b"));
                await Expect(segText).ToHaveClassAsync(new Regex(@"\bemoji-big\b"));
                var bg = await bubbleCard.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor");
                Assert.AreEqual("rgba(0, 0, 0, 0)", bg, $"Expected transparent bubble for '{text}', got {bg}");
                var fontSize = await segText.EvaluateAsync<double>("el => parseFloat(getComputedStyle(el).fontSize)");
                Assert.IsTrue(fontSize >= 50, $"Expected giant font-size >= 50px for '{text}', got {fontSize}px");
            }
            else
            {
                await Expect(bubbleCard).Not.ToHaveClassAsync(new Regex(@"\bsingle-emoji\b"));
                await Expect(segText).Not.ToHaveClassAsync(new Regex(@"\bemoji-big\b"));
            }
        }
    }

    [TestMethod]
    public async Task ThreadDrawerRolePromotionAndRapidThemeSwitchPersistenceFlow()
    {
        // 1. Register Owner (Alice) and create a direct-joinable group
        await NavigateAsync("/");
        var ownerEmail = $"rolea-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(ownerEmail);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Role Governance Group");
        await Page.Locator("input[name='newGroupDirectJoin']").CheckAsync();
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Role Governance Group");

        var threadUrl = Page.Url;
        var threadId = int.Parse(threadUrl.Split('/').Last());

        // 2. Register Member (Bob) in an isolated context and join the group via API
        await using var bobContext = await Context.Browser!.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = Http.BaseAddress!.ToString(),
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var bobPage = await bobContext.NewPageAsync();
        await bobPage.GotoAsync("/");
        var bobEmail = $"roleb-{Guid.NewGuid():N}@aiursoft.com";
        await bobPage.Locator("a[href*='/Account/Register']").ClickAsync();
        await bobPage.Locator("#Email").FillAsync(bobEmail);
        await bobPage.Locator("#Password").FillAsync("Test-Password-123");
        await bobPage.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await bobPage.Locator("main button[type=submit]").ClickAsync();
        await Expect(bobPage).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(bobPage);

        var joinStatus = await bobPage.EvaluateAsync<int>($$"""
            async () => {
                const r = await fetch('/api/threads/{{threadId}}/join', { method: 'POST' });
                return r.status;
            }
            """);
        Assert.IsTrue(joinStatus is >= 200 and < 300, $"Bob failed to join group: HTTP {joinStatus}");

        // 3. Owner opens ThreadDrawer: verify Bob starts as regular Member (only 1 role-tag: Owner),
        //    promotes Bob to Admin (USER_THREAD_ROLE.Admin = 0), then demotes back to Member.
        await Page.Locator("#btn-thread-menu").ClickAsync();
        await Page.Locator("#btn-thread-info").ClickAsync();
        var drawer = Page.Locator("kahla-thread-drawer");
        var roleTags = drawer.Locator(".role-tag");
        var promoteBtn = drawer.Locator(".member-actions .action-compact").First;
        await Expect(promoteBtn).ToBeVisibleAsync();
        await Expect(roleTags).ToHaveCountAsync(1);
        await Expect(roleTags.First).ToHaveTextAsync("Owner");
        await Expect(promoteBtn).ToHaveTextAsync("Admin");

        await promoteBtn.ClickAsync();
        await Expect(roleTags).ToHaveCountAsync(2);
        await Expect(roleTags.Nth(1)).ToHaveTextAsync("Admin");
        await Expect(promoteBtn).ToHaveTextAsync("Demote");

        await promoteBtn.ClickAsync();
        await Expect(roleTags).ToHaveCountAsync(1);
        await Expect(promoteBtn).ToHaveTextAsync("Admin");

        // 4. Rapid 0ms theme color + dark mode clicks with an artificially delayed first PUT must
        //    serialize cleanly so Sakura Dark persists across full page reload.
        await Page.GotoAsync("/app#/theme");
        await Expect(Page.Locator("#view-theme")).ToBeVisibleAsync();

        var firstPutRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var putBodies = new List<string>();
        await Page.RouteAsync("**/api/session/preferences", async route =>
        {
            if (string.Equals(route.Request.Method, "PUT", StringComparison.OrdinalIgnoreCase))
            {
                var body = route.Request.PostData ?? string.Empty;
                int index;
                lock (putBodies)
                {
                    putBodies.Add(body);
                    index = putBodies.Count;
                }

                if (index == 1)
                {
                    await firstPutRelease.Task;
                }
            }

            await route.ContinueAsync();
        });

        try
        {
            // Click Sakura (themeId=3) and immediately Dark (themeId=5) before the first PUT finishes
            await Page.Locator("[data-theme-color='sakura']").ClickAsync();
            await Page.Locator("[data-theme-mode='dark']").ClickAsync();
            await Task.Delay(120);
            firstPutRelease.TrySetResult();

            // Wait until the serialized second PUT (themeId=5) has settled on the server
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                int count;
                lock (putBodies) count = putBodies.Count;
                if (count >= 2) break;
                await Task.Delay(50);
            }
            await Task.Delay(250);
        }
        finally
        {
            firstPutRelease.TrySetResult();
            await Page.UnrouteAsync("**/api/session/preferences");
        }

        await Page.ReloadAsync();
        await Expect(Page.Locator("#view-theme")).ToBeVisibleAsync();
        await Expect(Page.Locator("[data-theme-color='sakura']")).ToHaveClassAsync(new Regex(@"\bselected\b"));
        await Expect(Page.Locator("[data-theme-mode='dark']")).ToHaveClassAsync(new Regex(@"\bselected\b"));
        Assert.AreEqual("dark", await Page.EvaluateAsync<string>("() => document.documentElement.dataset.theme ?? ''"));
        Assert.IsTrue(
            (await Page.EvaluateAsync<string>("() => document.documentElement.className")).Contains("sakura", StringComparison.OrdinalIgnoreCase),
            "Expected Sakura theme class to persist after reload.");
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

    [TestMethod]
    public async Task Wave1FrontendSecurityAndUiQuickHealFlow()
    {
        await NavigateAsync("/");
        var email = $"wave1ui-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));
        await AcceptLegalGateIfVisibleAsync(Page);

        // 1. Switch to Crimson Dark and verify Theme page shows Crimson + Appearance (never Communist / Accent color)
        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='theme']").ClickAsync();
        await Expect(Page.Locator("#view-theme")).ToBeVisibleAsync();
        var themeText = await Page.Locator("#view-theme").InnerTextAsync();
        Assert.Contains("Crimson", themeText);
        Assert.Contains("Appearance", themeText);
        Assert.DoesNotContain("Communist", themeText);
        Assert.DoesNotContain("Accent color", themeText);
        await Page.Locator("[data-theme-color='crimson']").ClickAsync();
        await Page.Locator("[data-theme-mode='dark']").ClickAsync();

        // 2. Verify About page has zero internal developer jargon & no bare ()
        await Page.Locator("a[data-route='about']").ClickAsync();
        await Expect(Page.Locator("#view-about")).ToBeVisibleAsync();
        var aboutText = await Page.Locator("#view-about").InnerTextAsync();
        Assert.Contains("AIURSOFT LIMITED", aboutText);
        Assert.Contains("abuse@aiursoft.com", aboutText);
        Assert.DoesNotContain("IndexedDB", aboutText);
        Assert.DoesNotContain("ArrayDb", aboutText);
        Assert.DoesNotContain("Multiplexed WebSocket", aboutText);
        Assert.DoesNotContain("()", aboutText);

        // 3. Verify Settings page hides dead email notifications switch & VAPID dev jargon
        await Page.Locator("a[data-route='settings']").ClickAsync();
        await Expect(Page.Locator("#view-settings")).ToBeVisibleAsync();
        var settingsText = await Page.Locator("#view-settings").InnerTextAsync();
        Assert.DoesNotContain("Enable email notifications", settingsText);
        Assert.DoesNotContain("VAPID", settingsText);

        // 4. Verify Dark Welcome page Find Contacts button is visible with readable non-black foreground
        await Page.Locator("a.kahla-nav-link[data-route='conversations']").ClickAsync();
        var findContactsBtn = Page.Locator("a.welcome-pill");
        await Expect(findContactsBtn).ToBeVisibleAsync();
        var colorInfo = await findContactsBtn.EvaluateAsync<string>(
            "el => getComputedStyle(el).color + '|' + getComputedStyle(el).backgroundColor");
        var parts = colorInfo.Split('|');
        Assert.AreNotEqual(parts[0], parts[1], $"Find Contacts text and background must contrast: {colorInfo}");

        // 5. Create group, verify empty chat state has no IndexedDB/ArrayDb jargon, then inject poison-pill & LogOff-card messages
        await Page.Locator("#btn-new-group").ClickAsync();
        await Page.Locator("#new-group-name-input").FillAsync("Security Hardening Room");
        await Page.Locator("#btn-create-group-submit").ClickAsync();
        await Expect(Page.Locator("#active-thread-name")).ToHaveTextAsync("Security Hardening Room");
        var emptyStateText = await Page.Locator("#chat-message-list").InnerTextAsync();
        Assert.DoesNotContain("IndexedDB", emptyStateText);
        Assert.DoesNotContain("ArrayDb", emptyStateText);

        var threadId = int.Parse(Regex.Match(Page.Url, @"/conversations/(\d+)").Groups[1].Value);
        // Send a poison-pill image segment (content: null) + malicious contact card with /Account/LogOff + external tracking URL
        var pushResp = await Page.APIRequest.PostAsync($"/api/messages/{threadId}", new()
        {
            DataObject = new
            {
                commits = new object[]
                {
                    new { content = "{\"version\":2,\"segments\":[{\"type\":\"image\",\"content\":null}]}" },
                    new { content = "{\"version\":2,\"segments\":[{\"type\":\"contact-card\",\"content\":{\"userid\":\"u1\",\"name\":\"Trap LogOff\",\"avatar\":\"/Account/LogOff\"}}]}" },
                    new { content = "{\"version\":2,\"segments\":[{\"type\":\"contact-card\",\"content\":{\"userid\":\"u2\",\"name\":\"Trap Pixel\",\"avatar\":\"https://evil.example/pixel.png\"}}]}" }
                }
            }
        });
        Assert.IsTrue(pushResp.Ok, $"Push test messages failed: HTTP {pushResp.Status}");

        await Expect(Page.Locator("[data-offset='0']")).ToBeVisibleAsync();
        await Expect(Page.Locator("[data-offset='1'] img.contact-card-avatar")).ToHaveAttributeAsync("src", "/logo.svg");
        await Expect(Page.Locator("[data-offset='2'] img.contact-card-avatar")).ToHaveAttributeAsync("src", "/logo.svg");

        // User must STILL be authenticated (LogOff card did not force-logout!)
        var meCheck = await Page.APIRequest.GetAsync("/api/session/me");
        Assert.IsTrue(meCheck.Ok, "User must remain signed in after viewing a contact-card with avatar=/Account/LogOff.");
    }


    [TestMethod]
    public async Task Wave2LandingLegalPagesAnd18PlusGateFlow()
    {
        // 1. Anonymous landing page (desktop + mobile viewport) renders Logo, Sign in, and unclipped footer legal links
        await NavigateAsync("/");
        await Expect(Page.Locator("#main-slogan")).ToHaveTextAsync("Aiursoft Kahla");
        await Expect(Page.Locator("#landing-sign-in-btn")).ToBeVisibleAsync();
        await Expect(Page.Locator("footer a[href='/terms']")).ToBeVisibleAsync();
        await Expect(Page.Locator("footer a[href='/aup']")).ToBeVisibleAsync();
        await Expect(Page.Locator("footer a[href='/privacy']")).ToBeVisibleAsync();
        await Expect(Page.Locator("footer a[href='mailto:abuse@aiursoft.com']")).ToBeVisibleAsync();

        // Check mobile 390x844 dark scheme: footer stays inside document width and fully visible on scroll
        await using var mobileCtx = await Context.Browser!.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = Http.BaseAddress!.ToString(),
            ViewportSize = new ViewportSize { Width = 390, Height = 844 },
            ColorScheme = ColorScheme.Dark
        });
        var mobilePage = await mobileCtx.NewPageAsync();
        await mobilePage.GotoAsync("/");
        await Expect(mobilePage.Locator("#landing-sign-in-btn")).ToBeVisibleAsync();
        var mobileFooter = mobilePage.Locator("footer.kahla-landing-footer");
        await mobileFooter.ScrollIntoViewIfNeededAsync();
        await Expect(mobileFooter.Locator("a[href='/privacy']")).ToBeVisibleAsync();
        var horizontalOverflow = await mobilePage.EvaluateAsync<bool>("() => document.documentElement.scrollWidth > window.innerWidth + 1");
        Assert.IsFalse(horizontalOverflow, "Mobile landing page must not horizontally overflow.");

        // 2. Anonymous legal trio pages render HTTP 200 without auth
        foreach (var (path, expectedText, expectedEmail) in new[]
                 {
                     ("/terms", "Kahla Terms of Service", "legal@aiursoft.com"),
                     ("/aup", "Kahla Acceptable Use Policy", "abuse@aiursoft.com"),
                     ("/privacy", "Kahla Privacy Notice", "privacy@aiursoft.com")
                 })
        {
            await NavigateAsync(path);
            await Expect(Page.Locator("article.kahla-legal-article h1")).ToContainTextAsync(expectedText);
            await Expect(Page.Locator("article.kahla-legal-article")).ToContainTextAsync(expectedEmail);
        }

        // 3. First entry into /app shows blocking 18+ & Legal Terms gate; button stays disabled until checked
        await NavigateAsync("/");
        var email = $"wave2-gate-{Guid.NewGuid():N}@aiursoft.com";
        await Page.Locator("a[href*='/Account/Register']").ClickAsync();
        await Page.Locator("#Email").FillAsync(email);
        await Page.Locator("#Password").FillAsync("Test-Password-123");
        await Page.Locator("#ConfirmPassword").FillAsync("Test-Password-123");
        await Page.Locator("main button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/app#/conversations$", RegexOptions.IgnoreCase));

        var gate = Page.Locator("#kahla-legal-gate");
        await Expect(gate).ToBeVisibleAsync();
        await Expect(gate.Locator("a[href='/terms']")).ToBeVisibleAsync();
        await Expect(gate.Locator("a[href='/aup']")).ToBeVisibleAsync();
        await Expect(gate.Locator("a[href='/privacy']")).ToBeVisibleAsync();

        var checkbox = Page.Locator("#legal-gate-checkbox");
        var continueBtn = Page.Locator("#legal-gate-continue-btn");
        await Expect(checkbox).Not.ToBeCheckedAsync();
        await Expect(continueBtn).ToBeDisabledAsync();

        await checkbox.CheckAsync();
        await Expect(continueBtn).ToBeEnabledAsync();
        await continueBtn.ClickAsync();
        await Expect(gate).ToBeHiddenAsync();

        // 4. Reloading /app must NOT show the 18+ gate again (persisted in DB)
        await Page.ReloadAsync();
        await Expect(Page.Locator("#kahla-user-email")).ToHaveTextAsync(email);
        await Expect(gate).ToBeHiddenAsync();

        // 5. About and Settings expose Terms / AUP / Privacy links
        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='about']").ClickAsync();
        await Expect(Page.Locator("#view-about a[href='/terms']")).ToBeVisibleAsync();
        await Expect(Page.Locator("#view-about a[href='/aup']")).ToBeVisibleAsync();
        await Expect(Page.Locator("#view-about a[href='/privacy']")).ToBeVisibleAsync();

        await Page.Locator("a.kahla-nav-link[data-route='me']").ClickAsync();
        await Page.Locator("a[data-route='settings']").ClickAsync();
        await Expect(Page.Locator("#view-settings a[href='/terms']")).ToBeVisibleAsync();
        await Expect(Page.Locator("#view-settings a[href='/aup']")).ToBeVisibleAsync();
        await Expect(Page.Locator("#view-settings a[href='/privacy']")).ToBeVisibleAsync();
    }

    private static async Task AcceptLegalGateIfVisibleAsync(IPage page)
    {
        var gate = page.Locator("#kahla-legal-gate");
        // Wait briefly for /api/session/me hydration so the modal either renders or confirms already accepted.
        try
        {
            await gate.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 3000 });
        }
        catch (TimeoutException)
        {
            return;
        }

        await page.Locator("#legal-gate-checkbox").CheckAsync();
        await page.Locator("#legal-gate-continue-btn").ClickAsync();
        await Expect(gate).ToBeHiddenAsync();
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
            response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath.StartsWith("/upload/avatar/", StringComparison.Ordinal));
        Assert.IsTrue(upload.Ok, $"Avatar upload returned HTTP {upload.Status}.");
        await Expect(uploader.Locator(".dropify-render img[src^='data:image/png']")).ToBeVisibleAsync();
        await Expect(form.Locator("input[name=AvatarUrl]")).ToHaveValueAsync(new Regex($"^avatar/[^/]+/{Regex.Escape(name)}$"));

        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Manage(?:/Index)?\\?Message=ChangeAvatarSuccess$", RegexOptions.IgnoreCase));
        await Expect(Page.Locator(".alert-success[role=alert]")).ToBeVisibleAsync();
    }

    private async Task ExpectCurrentAvatarAsync(string name)
    {
        var avatar = Page.Locator($"img.rounded-circle[src$='/{name}?w=256&square=true']");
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

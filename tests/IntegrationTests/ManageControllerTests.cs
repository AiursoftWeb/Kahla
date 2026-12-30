using System.Net;
using System.Security.Claims;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Controllers;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Moderation;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class ManageControllerTests : TestBase
{
    [TestMethod]
    public async Task TestManageWorkflow()
    {
        await LoginAsAdmin();

        // Ensure AllowUserAdjustNickname is true
        using (var scope = Server!.Services.CreateScope())
        {
            var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settingsService.UpdateSettingAsync(SettingsMap.AllowUserAdjustNickname, "True");
        }

        // 1. Index
        var indexResponse = await Http.GetAsync("/Manage/Index");
        indexResponse.EnsureSuccessStatusCode();

        // 2. ChangePassword (GET)
        var changePasswordPage = await Http.GetAsync("/Manage/ChangePassword");
        changePasswordPage.EnsureSuccessStatusCode();

        // 3. ChangeProfile (GET)
        var changeProfilePage = await Http.GetAsync("/Manage/ChangeProfile");
        changeProfilePage.EnsureSuccessStatusCode();

        // 4. ChangeAvatar (GET)
        var changeAvatarPage = await Http.GetAsync("/Manage/ChangeAvatar");
        changeAvatarPage.EnsureSuccessStatusCode();
    }

    [TestMethod]
    public async Task TestChangePasswordFailure()
    {
        await RegisterAndLoginAsync();

        // Test with wrong old password
        var response = await PostForm("/Manage/ChangePassword", new Dictionary<string, string>
        {
            { "OldPassword", "WrongPassword" },
            { "NewPassword", "NewPassword123!" },
            { "ConfirmPassword", "NewPassword123!" }
        });

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Incorrect password.", html);
    }

    [TestMethod]
    public async Task TestChangeProfileFailure()
    {
        await RegisterAndLoginAsync();

        // Test with invalid model (empty name)
        var response = await PostForm("/Manage/ChangeProfile", new Dictionary<string, string>
        {
            { "Name", "" }
        });

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        // Should stay on the same page with validation error
    }

    [TestMethod]
    public async Task TestChangeAvatarInvalidImage()
    {
        await RegisterAndLoginAsync();
        var meResp = await Http.GetAsync("/api/session/me");
        meResp.EnsureSuccessStatusCode();
        var meDoc = System.Text.Json.JsonDocument.Parse(await meResp.Content.ReadAsStringAsync());
        var currentUserId = meDoc.RootElement.GetProperty("id").GetString()!;

        // Upload a non-image file into the user's own avatar folder
        var content = new StringContent("Not an image");
        var multipartContent = new MultipartFormDataContent();
        multipartContent.Add(content, "file", "test.txt");

        var storage = GetService<StorageService>();
        var uploadUrl = storage.GetUploadUrl($"avatar/{currentUserId}", isVault: false);
        var uploadResponse = await Http.PostAsync(uploadUrl, multipartContent);
        uploadResponse.EnsureSuccessStatusCode();
        var uploadResult = await uploadResponse.Content.ReadFromJsonAsync<UploadResult>();
        string path = uploadResult!.Path;

        var response = await PostForm("/Manage/ChangeAvatar", new Dictionary<string, string>
        {
            { "AvatarUrl", path }
        });

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("The file is not a valid image.", html);
    }

    [TestMethod]
    public async Task TestChangeAvatarAllowsJpegExtension()
    {
        await RegisterAndLoginAsync();

        var response = await Http.GetAsync("/Manage/ChangeAvatar");
        response.EnsureSuccessStatusCode();

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("data-allowed-file-extensions=\"png bmp jpg jpeg\"", html);
        Assert.Contains("data-valid-extensions=\"png bmp jpg jpeg\"", html);
        Assert.Contains("src=\"/scripts/file-upload.js", html);
    }

    [TestMethod]
    public async Task DeleteAccountPostInOidcModePurgesUserAndSignsOutOidcScheme()
    {
        var (email, _) = await RegisterAndLoginAsync();

        using var scope = Server!.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var userManager = sp.GetRequiredService<UserManager<User>>();
        var user = await userManager.FindByEmailAsync(email);
        Assert.IsNotNull(user);

        var existingSettings = sp.GetRequiredService<IOptions<AppSettings>>().Value;
        var controller = new ManageController(
            sp.GetRequiredService<ImageProcessingService>(),
            sp.GetRequiredService<StorageService>(),
            sp.GetRequiredService<IStringLocalizer<ManageController>>(),
            Options.Create(new AppSettings
            {
                AuthProvider = "OIDC",
                OIDC = existingSettings.OIDC,
                Local = existingSettings.Local
            }),
            userManager,
            sp.GetRequiredService<SignInManager<User>>(),
            sp.GetRequiredService<GlobalSettingsService>(),
            sp.GetRequiredService<UserDisplayCacheService>(),
            sp.GetRequiredService<ModerationService>(),
            sp.GetRequiredService<ILogger<ManageController>>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, user.Id)],
                        IdentityConstants.ApplicationScheme))
                }
            }
        };

        var result = await controller.DeleteAccountPost();
        var signOut = result as SignOutResult;
        Assert.IsNotNull(signOut, "OIDC DeleteAccountPost must return SignOutResult to sign out of IdP and prevent 1-second silent respawn.");
        CollectionAssert.Contains(signOut.AuthenticationSchemes.ToList(), IdentityConstants.ApplicationScheme);
        CollectionAssert.Contains(signOut.AuthenticationSchemes.ToList(), OpenIdConnectDefaults.AuthenticationScheme);
        Assert.IsNull(await userManager.FindByIdAsync(user.Id), "User must be deleted before returning OIDC SignOutResult.");
    }

    private class UploadResult
    {
        public string Path { get; init; } = string.Empty;
    }
}

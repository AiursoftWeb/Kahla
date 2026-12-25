using System.Net;
using System.Globalization;
using Aiursoft.DbTools;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Microsoft.EntityFrameworkCore;
using static Aiursoft.WebTools.Extends;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class GlobalSettingsTests : TestBase
{
    [TestMethod]
    [DataRow("en-US")]
    [DataRow("de-DE")]
    [DataRow("tr-TR")]
    public async Task NumericSettingsKeepInvariantValuesAcrossCultures(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            using var scope = Server!.Services.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settings.UpdateSettingAsync(SettingsMap.DummyNumber, "123.45");

            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var stored = await db.GlobalSettings.AsNoTracking()
                .SingleAsync(setting => setting.Key == SettingsMap.DummyNumber);
            Assert.AreEqual("123.45", stored.Value);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.AreEqual("123.45", await settings.GetSettingValueAsync(SettingsMap.DummyNumber));
            await LoginAsAdmin();
            var html = await Http.GetStringAsync("/GlobalSettings/Index");
            Assert.Contains("type=\"number\" step=\"any\" name=\"Value\" value=\"123.45\"", html);

            await settings.UpdateSettingAsync(SettingsMap.DummyNumber, "123");
            Assert.AreEqual(123, await settings.GetIntSettingAsync(SettingsMap.DummyNumber));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [TestMethod]
    [DataRow("123,45")]
    [DataRow("1,234")]
    [DataRow("NaN")]
    [DataRow("Infinity")]
    [DataRow("-Infinity")]
    [DataRow("1e309")]
    public async Task InvalidNumericSettingsDoNotReplaceStoredValues(string value)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            using var scope = Server!.Services.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settings.UpdateSettingAsync(SettingsMap.DummyNumber, "12.5");
            foreach (var cultureName in new[] { "en-US", "de-DE" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                    settings.UpdateSettingAsync(SettingsMap.DummyNumber, value));
                Assert.AreEqual("12.5", await settings.GetSettingValueAsync(SettingsMap.DummyNumber));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [TestMethod]
    public async Task SecretSettingsAreEncryptedHiddenAndRespectConfigurationOverrides()
    {
        const string key = "IntegrationTest_Secret";
        var definition = new Models.GlobalSettingDefinition
        {
            Key = key, Name = "Test secret", Description = "Test only", DefaultValue = "",
            Type = Models.SettingType.Secret
        };
        SettingsMap.Definitions.Add(definition);
        try
        {
            using var scope = Server!.Services.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settings.UpdateSettingAsync(key, "private-test-value");
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var stored = await db.GlobalSettings.SingleAsync(item => item.Key == key);
            Assert.StartsWith("protected:v1:", stored.Value!);
            Assert.DoesNotContain("private-test-value", stored.Value!);
            Assert.AreEqual("private-test-value", await settings.GetSettingValueAsync(key));
            await LoginAsAdmin();
            var html = await Http.GetStringAsync("/GlobalSettings/Index");
            Assert.Contains(key, html);
            Assert.DoesNotContain("private-test-value", html);
            Assert.DoesNotContain(stored.Value!, html);
            var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            configuration[$"GlobalSettings:{key}"] = "override-test-value";
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>().Remove($"global-setting-{key}");
            Assert.AreEqual("override-test-value", await settings.GetSettingValueAsync(key));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => settings.UpdateSettingAsync(key, "replacement"));
            Assert.DoesNotContain("override-test-value", await Http.GetStringAsync("/GlobalSettings/Index"));
            configuration[$"GlobalSettings:{key}"] = null;
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>().Remove($"global-setting-{key}");
            await settings.UpdateSettingAsync(key, "");
            Assert.AreEqual("", await settings.GetSettingValueAsync(key));
        }
        finally { SettingsMap.Definitions.Remove(definition); }
    }

    [TestMethod]
    public async Task TestAllowUserAdjustNicknameSetting()
    {
        // 1. Login as admin
        await LoginAsAdmin();

        // 2. Disable Allow_User_Adjust_Nickname
        using (var scope = Server!.Services.CreateScope())
        {
            var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settingsService.UpdateSettingAsync(SettingsMap.AllowUserAdjustNickname, "False");
        }

        // 3. Verify that the "Change your profile" link is NOT visible on Manage/Index
        var manageIndexResponse = await Http.GetAsync("/Manage/Index");
        var manageIndexHtml = await manageIndexResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Change your profile", manageIndexHtml);

        // 4. Verify that accessing /Manage/ChangeProfile directly returns BadRequest
        var changeProfileResponse = await Http.GetAsync("/Manage/ChangeProfile");
        Assert.AreEqual(HttpStatusCode.BadRequest, changeProfileResponse.StatusCode);

        // 5. Enable Allow_User_Adjust_Nickname
        using (var scope = Server!.Services.CreateScope())
        {
            var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settingsService.UpdateSettingAsync(SettingsMap.AllowUserAdjustNickname, "True");
        }

        // 6. Verify that the "Change your profile" link IS visible on Manage/Index
        manageIndexResponse = await Http.GetAsync("/Manage/Index");
        manageIndexHtml = await manageIndexResponse.Content.ReadAsStringAsync();
        Assert.Contains("Change your profile", manageIndexHtml);

        // 7. Verify that accessing /Manage/ChangeProfile directly returns OK
        changeProfileResponse = await Http.GetAsync("/Manage/ChangeProfile");
        Assert.AreEqual(HttpStatusCode.OK, changeProfileResponse.StatusCode);
    }

    [TestMethod]
    public async Task TestAdminManageSettings()
    {
        // 1. Login as admin
        await LoginAsAdmin();

        // 2. Access Global Settings Index
        var settingsResponse = await Http.GetAsync("/GlobalSettings/Index");
        settingsResponse.EnsureSuccessStatusCode();
        var settingsHtml = await settingsResponse.Content.ReadAsStringAsync();
        Assert.Contains("Global Settings", settingsHtml);
        Assert.Contains(SettingsMap.AllowUserAdjustNickname, settingsHtml);

        // 3. Change setting via UI
        var editResponse = await PostForm("/GlobalSettings/Edit", new Dictionary<string, string>
        {
            { "Key", SettingsMap.AllowUserAdjustNickname },
            { "Value", "False" }
        }, tokenUrl: "/GlobalSettings/Index");
        Assert.AreEqual(HttpStatusCode.Found, editResponse.StatusCode);

        // 4. Verify setting changed in DB
        using (var scope = Server!.Services.CreateScope())
        {
            var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            var value = await settingsService.GetBoolSettingAsync(SettingsMap.AllowUserAdjustNickname);
            Assert.IsFalse(value);
        }
    }

    [TestMethod]
    public async Task TestGlobalSettingsServiceValidation()
    {
        using var scope = Server!.Services.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();

        // Test non-defined setting
        try
        {
            await settingsService.UpdateSettingAsync("InvalidKey", "Value");
            Assert.Fail("Should have thrown InvalidOperationException");
        }
        catch (InvalidOperationException) { }

        // Test Bool validation
        try
        {
            await settingsService.UpdateSettingAsync(SettingsMap.AllowUserAdjustNickname, "NotABool");
            Assert.Fail("Should have thrown InvalidOperationException");
        }
        catch (InvalidOperationException) { }

        // Test Number validation
        try
        {
            await settingsService.UpdateSettingAsync(SettingsMap.DummyNumber, "NotANumber");
            Assert.Fail("Should have thrown InvalidOperationException");
        }
        catch (InvalidOperationException) { }
        
        await settingsService.UpdateSettingAsync(SettingsMap.DummyNumber, "123.45");
        Assert.AreEqual("123.45", await settingsService.GetSettingValueAsync(SettingsMap.DummyNumber));

        // Test Choice validation
        try
        {
            await settingsService.UpdateSettingAsync(SettingsMap.DummyChoice, "InvalidChoice");
            Assert.Fail("Should have thrown InvalidOperationException");
        }
        catch (InvalidOperationException) { }
        
        await settingsService.UpdateSettingAsync(SettingsMap.DummyChoice, "B");
        Assert.AreEqual("B", await settingsService.GetSettingValueAsync(SettingsMap.DummyChoice));

        // Test File validation (empty)
        try
        {
            await settingsService.UpdateSettingAsync(SettingsMap.ProjectLogo, "");
            Assert.Fail("Should have thrown InvalidOperationException");
        }
        catch (InvalidOperationException) { }

        // Test File validation (not found)
        try
        {
            await settingsService.UpdateSettingAsync(SettingsMap.ProjectLogo, "non-existing-file.png");
            Assert.Fail("Should have thrown InvalidOperationException");
        }
        catch (InvalidOperationException) { }
        
        // Test File validation (valid file)
        var storage = scope.ServiceProvider.GetRequiredService<StorageService>();
        var filePath = await storage.Save("test.png", new FormFile(new MemoryStream([1, 2, 3]), 0, 3, "test", "test.png"), isVault: false);
        await settingsService.UpdateSettingAsync(SettingsMap.ProjectLogo, filePath);
        var logoValue = await settingsService.GetSettingValueAsync(SettingsMap.ProjectLogo);
        Assert.AreEqual(filePath, logoValue);
    }

    [TestMethod]
    public async Task TestDatabaseFallbackAndCache()
    {
        using var scope = Server!.Services.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var dbContext = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        
        // Since it's not in Definitions, we can't update it via service easily without it being defined.
        // But we can test hitting the database for an existing key after clearing cache.
        
        await settingsService.UpdateSettingAsync(SettingsMap.Icp, "ICP123");
        Assert.AreEqual("ICP123", await settingsService.GetSettingValueAsync(SettingsMap.Icp));
        
        // Modify DB directly
        var setting = await dbContext.GlobalSettings.FirstAsync(s => s.Key == SettingsMap.Icp);
        setting.Value = "ICP456";
        await dbContext.SaveChangesAsync();
        
        // Should still be cached
        Assert.AreEqual("ICP123", await settingsService.GetSettingValueAsync(SettingsMap.Icp));
        
        // In a real scenario, cache expires or is cleared.
        // We can't easily clear the cache here without getting the IMemoryCache.
        var cache = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
        cache.Remove($"global-setting-{SettingsMap.Icp}");
        
        Assert.AreEqual("ICP456", await settingsService.GetSettingValueAsync(SettingsMap.Icp));
    }

    [TestMethod]
    public async Task TestGetIntSettingAsync()
    {
        using var scope = Server!.Services.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        
        // Test with non-number value
        var value = await settingsService.GetIntSettingAsync(SettingsMap.ProjectName);
        Assert.AreEqual(0, value);
    }
    
    [TestMethod]
    public async Task TestGetBoolSettingAsyncInvalid()
    {
        using var scope = Server!.Services.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        
        // Test with non-bool value
        var value = await settingsService.GetBoolSettingAsync(SettingsMap.ProjectName);
        Assert.IsFalse(value);
    }

    [TestMethod]
    public async Task TestUpdateSettingOverriddenByConfig()
    {
        // Start a new server with an overridden setting
        using var reservation = new TestPortReservation();
        Environment.SetEnvironmentVariable($"GlobalSettings__{SettingsMap.BrandName}", "OverriddenBrand");
        try
        {
            await using var server = await AppAsync<Startup>([], port: reservation.Port);
            reservation.ConfigureServer(server);
            await server.UpdateDbAsync<TemplateDbContext>();
            await server.StartAsync();

            using var scope = server.Services.CreateScope();
            var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();

            // Verify it is overridden
            Assert.IsTrue(settingsService.IsOverriddenByConfig(SettingsMap.BrandName));
            Assert.AreEqual("OverriddenBrand", await settingsService.GetSettingValueAsync(SettingsMap.BrandName));

            // Try to update it
            try
            {
                await settingsService.UpdateSettingAsync(SettingsMap.BrandName, "NewValue");
                Assert.Fail("Should have thrown InvalidOperationException because it is overridden by config.");
            }
            catch (InvalidOperationException ex)
            {
                Assert.Contains("is overridden by configuration", ex.Message);
            }

            await server.StopAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable($"GlobalSettings__{SettingsMap.BrandName}", null);
        }
    }
}

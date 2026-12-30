// ReSharper disable RedundantUsingDirective
// ReSharper disable RedundantSuppressNullableWarningExpression

using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.Authentication;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Moderation;
using Aiursoft.Kahla.Sqlite;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
[DoNotParallelize]
public class OidcAccountSynchronizerTests : TestBase
{
    [TestMethod]
    public async Task UserNameCollisionDoesNotBindTheExistingAccount()
    {
        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var synchronizer = scope.ServiceProvider.GetRequiredService<OidcAccountSynchronizer>();
        var suffix = Guid.NewGuid().ToString("N");
        var victim = CreateUser($"victim-{suffix}", "Victim", $"victim-{suffix}@example.com");
        Assert.IsTrue((await userManager.CreateAsync(victim)).Succeeded);

        var result = await synchronizer.SynchronizeAsync(new OidcUserProfile(
            LoginProvider: "OpenIdConnect",
            ProviderKey: $"attacker-sub-{suffix}",
            UserName: $"victim-{suffix}",
            DisplayName: "Attacker",
            Email: $"attacker-{suffix}@example.com",
            Roles: new HashSet<string>()));

        Assert.IsTrue(result.Succeeded);
        var attacker = await userManager.FindByLoginAsync("OpenIdConnect", $"attacker-sub-{suffix}");
        Assert.IsNotNull(attacker);
        Assert.AreNotEqual(victim.Id, attacker.Id);
        var unchangedVictim = await userManager.FindByIdAsync(victim.Id);
        Assert.AreEqual($"victim-{suffix}@example.com", unchangedVictim?.Email);
    }

    [TestMethod]
    public async Task FirstCompatibilityBindingUsesUniqueEmail()
    {
        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var synchronizer = scope.ServiceProvider.GetRequiredService<OidcAccountSynchronizer>();
        var suffix = Guid.NewGuid().ToString("N");
        var existingUser = CreateUser(
            $"local-{suffix}",
            "Local User",
            $"person-{suffix}@example.com");
        Assert.IsTrue((await userManager.CreateAsync(existingUser)).Succeeded);

        var result = await synchronizer.SynchronizeAsync(new OidcUserProfile(
            LoginProvider: "OpenIdConnect",
            ProviderKey: $"subject-{suffix}",
            UserName: $"external-{suffix}",
            DisplayName: "External User",
            Email: existingUser.Email!,
            Roles: new HashSet<string>()));

        Assert.IsTrue(result.Succeeded);
        var boundUser = await userManager.FindByLoginAsync("OpenIdConnect", $"subject-{suffix}");
        Assert.AreEqual(existingUser.Id, boundUser?.Id);
        Assert.AreEqual(existingUser.UserName, boundUser?.UserName);
        Assert.AreEqual("External User", boundUser?.DisplayName);
    }

    [TestMethod]
    public async Task ExistingSubjectBindingWinsOverAUserNameCollision()
    {
        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var synchronizer = scope.ServiceProvider.GetRequiredService<OidcAccountSynchronizer>();
        var suffix = Guid.NewGuid().ToString("N");
        var linkedUser = CreateUser($"linked-{suffix}", "Linked", $"linked-{suffix}@example.com");
        var collisionUser = CreateUser(
            $"collision-{suffix}",
            "Collision",
            $"collision-{suffix}@example.com");
        Assert.IsTrue((await userManager.CreateAsync(linkedUser)).Succeeded);
        Assert.IsTrue((await userManager.CreateAsync(collisionUser)).Succeeded);
        Assert.IsTrue((await userManager.AddLoginAsync(
            linkedUser,
            new UserLoginInfo("OpenIdConnect", $"stable-sub-{suffix}", "OpenIdConnect"))).Succeeded);

        var result = await synchronizer.SynchronizeAsync(new OidcUserProfile(
            LoginProvider: "OpenIdConnect",
            ProviderKey: $"stable-sub-{suffix}",
            UserName: collisionUser.UserName!,
            DisplayName: "Still Linked",
            Email: linkedUser.Email!,
            Roles: new HashSet<string>()));

        Assert.IsTrue(result.Succeeded);
        var boundUser = await userManager.FindByLoginAsync("OpenIdConnect", $"stable-sub-{suffix}");
        Assert.AreEqual(linkedUser.Id, boundUser?.Id);
        Assert.AreEqual(collisionUser.UserName, (await userManager.FindByIdAsync(collisionUser.Id))?.UserName);
    }

    [TestMethod]
    public async Task InvalidRoleFailsTheWholeSynchronizationResult()
    {
        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var synchronizer = scope.ServiceProvider.GetRequiredService<OidcAccountSynchronizer>();
        var suffix = Guid.NewGuid().ToString("N");
        var providerKey = $"invalid-role-sub-{suffix}";

        var result = await synchronizer.SynchronizeAsync(new OidcUserProfile(
            LoginProvider: "OpenIdConnect",
            ProviderKey: providerKey,
            UserName: $"invalid-role-{suffix}",
            DisplayName: "Invalid Role",
            Email: $"invalid-role-{suffix}@example.com",
            Roles: new HashSet<string> { new('r', 300) }));

        Assert.IsFalse(result.Succeeded);
        Assert.IsNull(await userManager.FindByLoginAsync("OpenIdConnect", providerKey));
    }

    [TestMethod]
    public async Task RetryingExecutionStrategySupportsRelationalSynchronization()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDataProtection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Path"] = Path.Combine(Path.GetTempPath(), $"kahla-oidc-test-{Guid.NewGuid():N}")
            })
            .Build();
        services.AddSingleton<IConfiguration>(config);
        services.AddDbContext<SqliteContext>(options => options
            .UseSqlite("Data Source=:memory:")
            .ReplaceService<IExecutionStrategyFactory, RetryingExecutionStrategyFactory>());
        services.AddScoped<TemplateDbContext>(provider => provider.GetRequiredService<SqliteContext>());
        services.AddIdentityCore<User>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<SqliteContext>();
        services.AddSingleton<StorageRootPathProvider>();
        services.AddSingleton<FeatureFoldersProvider>();
        services.AddSingleton<FileLockProvider>();
        services.AddScoped<StorageService>();
        services.AddScoped<GlobalSettingsService>();
        services.AddSingleton<UserDisplayCacheService>();
        services.AddSingleton<UserBanCacheService>();
        services.AddScoped<OidcAccountSynchronizer>();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SqliteContext>();
        await context.Database.OpenConnectionAsync();
        await context.Database.EnsureCreatedAsync();
        var synchronizer = scope.ServiceProvider.GetRequiredService<OidcAccountSynchronizer>();
        var suffix = Guid.NewGuid().ToString("N");

        var result = await synchronizer.SynchronizeAsync(new OidcUserProfile(
            LoginProvider: "OpenIdConnect",
            ProviderKey: $"retry-sub-{suffix}",
            UserName: $"retry-{suffix}",
            DisplayName: "Retry User",
            Email: $"retry-{suffix}@example.com",
            Roles: new HashSet<string>()));

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod]
    public async Task ColdStartConfigOidcBanPepperEnforcesSubjectBanWithoutDbRow()
    {
        const string envPepper = "cold-start-env-override-pepper-secret";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDataProtection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Path"] = Path.Combine(Path.GetTempPath(), $"kahla-oidc-pepper-{Guid.NewGuid():N}"),
                ["GlobalSettings:OidcBanPepper"] = envPepper
            })
            .Build();
        services.AddSingleton<IConfiguration>(config);
        services.AddDbContext<SqliteContext>(options => options
            .UseSqlite("Data Source=:memory:"));
        services.AddScoped<TemplateDbContext>(provider => provider.GetRequiredService<SqliteContext>());
        services.AddIdentityCore<User>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<SqliteContext>();
        services.AddSingleton<StorageRootPathProvider>();
        services.AddSingleton<FeatureFoldersProvider>();
        services.AddSingleton<FileLockProvider>();
        services.AddScoped<StorageService>();
        services.AddScoped<GlobalSettingsService>();
        services.AddSingleton<UserDisplayCacheService>();
        services.AddSingleton<UserBanCacheService>();
        services.AddScoped<OidcAccountSynchronizer>();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SqliteContext>();
        await context.Database.OpenConnectionAsync();
        await context.Database.EnsureCreatedAsync();

        // Seed a BannedOidcSubject using the env-overridden pepper with ZERO rows in GlobalSettings table
        const string providerKey = "banned-cold-start-sub-999";
        context.BannedOidcSubjects.Add(new BannedOidcSubject
        {
            SubjectHash = UserBanCacheService.ComputeSubjectHash(envPepper, "OpenIdConnect", providerKey),
            ReasonCategory = "ZeroTolerance"
        });
        await context.SaveChangesAsync();

        var synchronizer = scope.ServiceProvider.GetRequiredService<OidcAccountSynchronizer>();
        var result = await synchronizer.SynchronizeAsync(new OidcUserProfile(
            LoginProvider: "OpenIdConnect",
            ProviderKey: providerKey,
            UserName: "banned-cold",
            DisplayName: "Banned Cold",
            Email: "banned-cold@example.com",
            Roles: new HashSet<string>()));

        Assert.IsFalse(result.Succeeded, "Cold-start env-var OidcBanPepper must reject banned OIDC subjects even with no DB row.");
        Assert.IsTrue(result.Errors.Any(e => e.Code == "AccountBanned"));
    }

    private static User CreateUser(string userName, string displayName, string email)
    {
        var user = Activator.CreateInstance<User>();
        user.UserName = userName;
        user.DisplayName = displayName;
        user.Email = email;
        return user;
    }

    private sealed class RetryingExecutionStrategyFactory(ExecutionStrategyDependencies dependencies)
        : IExecutionStrategyFactory
    {
        public IExecutionStrategy Create() => new RetryingExecutionStrategy(dependencies);
    }

    private sealed class RetryingExecutionStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, 1, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => false;
    }
}

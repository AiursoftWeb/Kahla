using System.Security.Cryptography;
using System.Text;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Scanner.Abstractions;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Moderation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Services.Authentication;

public sealed record OidcUserProfile(
    string LoginProvider,
    string ProviderKey,
    string UserName,
    string DisplayName,
    string Email,
    IReadOnlySet<string> Roles);

public class OidcAccountSynchronizer(
    UserManager<User> userManager,
    RoleManager<IdentityRole> roleManager,
    TemplateDbContext dbContext,
    UserDisplayCacheService userDisplayCache,
    UserBanCacheService banCache,
    ILogger<OidcAccountSynchronizer> logger) : IScopedDependency
{
    public async Task<IdentityResult> SynchronizeAsync(
        OidcUserProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (profile.Roles.Any(role => string.IsNullOrWhiteSpace(role) || role.Length > 256))
        {
            return Failed("InvalidOidcRole", "OIDC role names must contain between 1 and 256 characters.");
        }

        try
        {
            if (!dbContext.Database.IsRelational())
            {
                return await SynchronizeCoreAsync(profile);
            }

            var strategy = dbContext.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
                var result = await SynchronizeCoreAsync(profile);
                if (!result.Succeeded)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return result;
                }

                await transaction.CommitAsync(cancellationToken);
                return IdentityResult.Success;
            });
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "OIDC account synchronization failed for provider {Provider}.", profile.LoginProvider);
            return Failed("OidcSynchronizationFailed", "OIDC account synchronization failed.");
        }
    }

    private async Task<IdentityResult> SynchronizeCoreAsync(OidcUserProfile profile)
    {
        // Line 1: Reject banned OIDC subjects BEFORE looking up or provisioning any local user
        // so deleting a banned account cannot respawn a fresh account on next sign-in.
        var pepper = banCache.TryGetCachedPepper();
        if (string.IsNullOrWhiteSpace(pepper))
        {
            pepper = await dbContext.GlobalSettings
                .AsNoTracking()
                .Where(s => s.Key == SettingsMap.OidcBanPepper)
                .Select(s => s.Value)
                .FirstOrDefaultAsync();
        }

        if (!string.IsNullOrWhiteSpace(pepper))
        {
            var subjectHash = UserBanCacheService.ComputeSubjectHash(pepper, profile.LoginProvider, profile.ProviderKey);
            var utcNow = DateTime.UtcNow;
            var isBannedSubject = await dbContext.BannedOidcSubjects
                .AsNoTracking()
                .AnyAsync(b => b.SubjectHash == subjectHash && (!b.ExpiresAtUtc.HasValue || b.ExpiresAtUtc.Value > utcNow));
            if (isBannedSubject)
            {
                logger.LogWarning("Rejected OIDC sign-in for banned subject on provider {Provider}.", profile.LoginProvider);
                return Failed("AccountBanned", "This account has been suspended.");
            }
        }

        var localUser = await userManager.FindByLoginAsync(profile.LoginProvider, profile.ProviderKey);
        var needsLoginBinding = localUser is null;

        if (localUser is null)
        {
            localUser = await userManager.FindByEmailAsync(profile.Email);
        }

        if (localUser is not null && localUser.IsCurrentlyBanned(DateTime.UtcNow))
        {
            logger.LogWarning("Rejected OIDC sign-in for suspended local user {UserId}.", localUser.Id);
            return Failed("AccountBanned", "This account has been suspended.");
        }

        if (localUser is null)
        {
            localUser = Activator.CreateInstance<User>();
            localUser.UserName = await GetAvailableUserNameAsync(profile.UserName, profile.ProviderKey);
            localUser.DisplayName = profile.DisplayName;
            localUser.Email = profile.Email;
            localUser.EmailConfirmed = true;

            var createResult = await userManager.CreateAsync(localUser);
            if (!createResult.Succeeded)
            {
                return createResult;
            }
        }
        else
        {
            localUser.DisplayName = profile.DisplayName;
            localUser.Email = profile.Email;
            localUser.EmailConfirmed = true;
            var updateResult = await userManager.UpdateAsync(localUser);
            if (!updateResult.Succeeded)
            {
                return updateResult;
            }
            userDisplayCache.Invalidate(localUser.Id);
        }

        if (needsLoginBinding)
        {
            var existingLogins = await userManager.GetLoginsAsync(localUser);
            if (existingLogins.Any(login =>
                    login.LoginProvider == profile.LoginProvider &&
                    login.ProviderKey != profile.ProviderKey))
            {
                return Failed(
                    "OidcEmailAlreadyBound",
                    "The email address is already bound to another subject from this OIDC provider.");
            }

            var addLoginResult = await userManager.AddLoginAsync(
                localUser,
                new UserLoginInfo(profile.LoginProvider, profile.ProviderKey, profile.LoginProvider));
            if (!addLoginResult.Succeeded)
            {
                return addLoginResult;
            }
        }

        foreach (var roleName in profile.Roles)
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                var createRoleResult = await roleManager.CreateAsync(new IdentityRole(roleName));
                if (!createRoleResult.Succeeded)
                {
                    return createRoleResult;
                }
            }
        }

        var localRoles = (await userManager.GetRolesAsync(localUser)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var roleName in profile.Roles.Except(localRoles, StringComparer.OrdinalIgnoreCase))
        {
            var addRoleResult = await userManager.AddToRoleAsync(localUser, roleName);
            if (!addRoleResult.Succeeded)
            {
                return addRoleResult;
            }
        }

        var rolesToRemove = localRoles.Except(profile.Roles, StringComparer.OrdinalIgnoreCase).ToArray();
        if (rolesToRemove.Length > 0)
        {
            var removeRolesResult = await userManager.RemoveFromRolesAsync(localUser, rolesToRemove);
            if (!removeRolesResult.Succeeded)
            {
                return removeRolesResult;
            }
        }

        return IdentityResult.Success;
    }

    private async Task<string> GetAvailableUserNameAsync(string requestedUserName, string providerKey)
    {
        if (await userManager.FindByNameAsync(requestedUserName) is null)
        {
            return requestedUserName;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(providerKey)))[..10].ToLowerInvariant();
        var prefix = requestedUserName.Length > 240 ? requestedUserName[..240] : requestedUserName;
        return $"{prefix}-{hash}";
    }

    private static IdentityResult Failed(string code, string description)
    {
        return IdentityResult.Failed(new IdentityError { Code = code, Description = description });
    }
}

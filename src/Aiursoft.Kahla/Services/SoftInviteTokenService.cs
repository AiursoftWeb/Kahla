using System.Text.Json;
using Aiursoft.Scanner.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace Aiursoft.Kahla.Services;

public sealed record SoftInviteGrant(
    int Version,
    int ThreadId,
    string InviterId,
    string InvitedUserId);

/// <summary>
/// Issues and verifies stateless, user-bound, time-limited soft-invite tokens using ASP.NET Core Data Protection.
/// </summary>
public class SoftInviteTokenService(IDataProtectionProvider dataProtectionProvider) : ISingletonDependency
{
    private const string ProtectorPurpose = "KahlaSoftInvite/v1";
    public const int CurrentVersion = 1;
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromDays(5);

    public (string Token, DateTime ExpireTimeUtc) CreateToken(
        int threadId,
        string inviterId,
        string invitedUserId,
        TimeSpan? lifetime = null)
    {
        var effectiveLifetime = lifetime ?? DefaultLifetime;
        var expireUtc = DateTime.UtcNow.Add(effectiveLifetime);
        var grant = new SoftInviteGrant(
            Version: CurrentVersion,
            ThreadId: threadId,
            InviterId: inviterId,
            InvitedUserId: invitedUserId);

        var protector = dataProtectionProvider
            .CreateProtector(ProtectorPurpose)
            .ToTimeLimitedDataProtector();
        var token = protector.Protect(JsonSerializer.Serialize(grant), effectiveLifetime);
        return (token, expireUtc);
    }

    public bool TryValidateToken(
        string token,
        out SoftInviteGrant grant,
        out DateTime expireTimeUtc)
    {
        grant = null!;
        expireTimeUtc = default;

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            var protector = dataProtectionProvider
                .CreateProtector(ProtectorPurpose)
                .ToTimeLimitedDataProtector();
            var payload = protector.Unprotect(token, out var expiration);
            var parsed = JsonSerializer.Deserialize<SoftInviteGrant>(payload);
            if (parsed is null ||
                parsed.Version != CurrentVersion ||
                parsed.ThreadId <= 0 ||
                string.IsNullOrWhiteSpace(parsed.InviterId) ||
                string.IsNullOrWhiteSpace(parsed.InvitedUserId))
            {
                return false;
            }

            grant = parsed;
            expireTimeUtc = expiration.UtcDateTime;
            return true;
        }
        catch
        {
            return false;
        }
    }
}

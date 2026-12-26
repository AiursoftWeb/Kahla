using System.Security.Cryptography;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.Push;

/// <summary>
/// Generates and manages RFC 8292 P-256 VAPID keys stored in GlobalSettings with environment override support.
/// </summary>
public class VapidKeyService(
    GlobalSettingsService globalSettingsService,
    ILogger<VapidKeyService> logger) : IScopedDependency
{
    public async Task EnsureKeysInitializedAsync()
    {
        var existingPublic = await globalSettingsService.GetSettingValueAsync(SettingsMap.VapidPublicKey);
        var existingPrivate = await globalSettingsService.GetSettingValueAsync(SettingsMap.VapidPrivateKey);

        if (!string.IsNullOrWhiteSpace(existingPublic) && !string.IsNullOrWhiteSpace(existingPrivate))
        {
            return;
        }

        if (globalSettingsService.IsOverriddenByConfig(SettingsMap.VapidPublicKey) ||
            globalSettingsService.IsOverriddenByConfig(SettingsMap.VapidPrivateKey))
        {
            logger.LogWarning("One of the VAPID keys is overridden by configuration while the other is empty; skipping automatic generation.");
            return;
        }

        var (publicKey, privateKey) = GenerateKeyPair();
        await globalSettingsService.UpdateSettingAsync(SettingsMap.VapidPublicKey, publicKey);
        await globalSettingsService.UpdateSettingAsync(SettingsMap.VapidPrivateKey, privateKey);
        logger.LogInformation("Generated and stored new Web Push VAPID key pair in GlobalSettings.");
    }

    public async Task<string> GetPublicKeyAsync()
    {
        await EnsureKeysInitializedAsync();
        return await globalSettingsService.GetSettingValueAsync(SettingsMap.VapidPublicKey);
    }

    public async Task<(string PublicKey, string PrivateKey)> GetKeyPairAsync()
    {
        await EnsureKeysInitializedAsync();
        var pub = await globalSettingsService.GetSettingValueAsync(SettingsMap.VapidPublicKey);
        var priv = await globalSettingsService.GetSettingValueAsync(SettingsMap.VapidPrivateKey);
        return (pub, priv);
    }

    public static (string PublicKey, string PrivateKey) GenerateKeyPair()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = ecdsa.ExportParameters(includePrivateParameters: true);

        // RFC 8292 uncompressed EC point: 0x04 || X (32 bytes) || Y (32 bytes)
        var publicBytes = new byte[65];
        publicBytes[0] = 0x04;
        var x = PadLeft32(parameters.Q.X!);
        var y = PadLeft32(parameters.Q.Y!);
        Buffer.BlockCopy(x, 0, publicBytes, 1, 32);
        Buffer.BlockCopy(y, 0, publicBytes, 33, 32);

        var privateBytes = PadLeft32(parameters.D!);
        return (ToBase64Url(publicBytes), ToBase64Url(privateBytes));
    }

    private static byte[] PadLeft32(byte[] raw)
    {
        if (raw.Length == 32)
        {
            return raw;
        }

        var padded = new byte[32];
        var copyLength = Math.Min(raw.Length, 32);
        Buffer.BlockCopy(raw, raw.Length - copyLength, padded, 32 - copyLength, copyLength);
        return padded;
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aiursoft.Kahla.Entities;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services.Push;

public enum WebPushSendOutcome
{
    Delivered,
    Gone,
    Failed
}

/// <summary>
/// Pure .NET 10 RFC 8291 (aes128gcm) + RFC 8292 (VAPID ES256) Web Push sender with zero third-party packages.
/// </summary>
public class WebPushSenderService(
    IHttpClientFactory httpClientFactory,
    ILogger<WebPushSenderService> logger) : IScopedDependency
{
    public const string DefaultSubject = "mailto:leadership@aiursoft.com";
    private const uint DefaultRecordSize = 4096;
    private const int AuthTagBytes = 16;
    private const int SaltBytes = 16;
    private const int UncompressedP256PointBytes = 65;

    private static readonly byte[] WebPushInfoPrefix = "WebPush: info\0"u8.ToArray();
    private static readonly byte[] CekInfo = "Content-Encoding: aes128gcm\0"u8.ToArray();
    private static readonly byte[] NonceInfo = "Content-Encoding: nonce\0"u8.ToArray();
    private static readonly byte[] JwtHeaderBytes = "{\"typ\":\"JWT\",\"alg\":\"ES256\"}"u8.ToArray();
    private readonly record struct VapidJwtCacheKey(string Audience, string Subject, string PublicKey);
    private sealed record CachedVapidJwt(string Jwt, DateTimeOffset RefreshAfterUtc);
    private static readonly ConcurrentDictionary<VapidJwtCacheKey, CachedVapidJwt> VapidJwtCache = new();
    private static readonly TimeSpan VapidJwtCacheTtl = TimeSpan.FromHours(1);
    private const int MaxVapidJwtCacheEntries = 256;

    public static bool IsAllowedEndpoint(string endpoint) => ValidatePushEndpoint(endpoint, out _);

    public static bool ValidatePushEndpoint(string endpoint, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return false;
        }

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var parsed) ||
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = parsed.DnsSafeHost.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(host) ||
            host == "localhost" ||
            host.EndsWith(".local", StringComparison.Ordinal) ||
            host.EndsWith(".localhost", StringComparison.Ordinal) ||
            host.EndsWith(".internal", StringComparison.Ordinal))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var ip) && IsDisallowedIp(ip))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsDisallowedIp(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) ||
            address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.IPv6None))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            // 0.0.0.0/8, 10.0.0.0/8, 100.64.0.0/10 (CGNAT/Tailscale), 127.0.0.0/8,
            // 169.254.0.0/16 (link-local/metadata), 172.16.0.0/12, 192.0.0.0/24,
            // 192.168.0.0/16, 198.18.0.0/15, 224.0.0.0/4 (multicast) and >= 240.0.0.0/4 (reserved)
            return b[0] == 0 ||
                   b[0] == 10 ||
                   (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||
                   b[0] == 127 ||
                   (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 0 && b[2] == 0) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 198 && (b[1] == 18 || b[1] == 19)) ||
                   b[0] >= 224;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            {
                return true;
            }

            var b = address.GetAddressBytes();
            // fc00::/7 Unique Local Addresses, ff00::/8 multicast
            return (b[0] & 0xFE) == 0xFC || b[0] == 0xFF;
        }

        return true;
    }

    public async Task<WebPushSendOutcome> SendAsync(
        Device device,
        string jsonPayload,
        string vapidPublicKey,
        string vapidPrivateKey,
        CancellationToken cancellationToken = default)
    {
        if (!ValidatePushEndpoint(device.PushEndpoint, out var endpointUri) || endpointUri == null)
        {
            logger.LogWarning("Skipping Web Push to disallowed endpoint for device {DeviceId}.", device.Id);
            return WebPushSendOutcome.Failed;
        }

        if (string.IsNullOrWhiteSpace(vapidPublicKey) || string.IsNullOrWhiteSpace(vapidPrivateKey))
        {
            logger.LogWarning("VAPID keys are not initialized; cannot send Web Push.");
            return WebPushSendOutcome.Failed;
        }

        byte[] body;
        string jwt;
        try
        {
            var plaintext = Encoding.UTF8.GetBytes(jsonPayload);
            body = EncryptAes128GcmPayload(plaintext, device.PushP256Dh, device.PushAuth);
            var audience = new Uri(endpointUri.GetLeftPart(UriPartial.Authority));
            jwt = BuildVapidJwt(audience, DefaultSubject, vapidPublicKey, vapidPrivateKey);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to encrypt Web Push payload for device {DeviceId}.", device.Id);
            return WebPushSendOutcome.Failed;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpointUri);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("Authorization", $"vapid t={jwt}, k={vapidPublicKey}");
        request.Headers.TryAddWithoutValidation("TTL", "86400");
        request.Headers.TryAddWithoutValidation("Urgency", "normal");

        try
        {
            var client = httpClientFactory.CreateClient("WebPush");
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return WebPushSendOutcome.Delivered;
            }

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return WebPushSendOutcome.Gone;
            }

            logger.LogWarning(
                "Web Push endpoint returned HTTP {StatusCode} for device {DeviceId}.",
                (int)response.StatusCode,
                device.Id);
            return WebPushSendOutcome.Failed;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Web Push delivery failed for device {DeviceId}.", device.Id);
            return WebPushSendOutcome.Failed;
        }
    }

    public static string BuildVapidJwt(
        Uri audienceUri,
        string subject,
        string publicKeyBase64Url,
        string privateKeyBase64Url,
        DateTimeOffset? now = null)
    {
        var audience = audienceUri.GetLeftPart(UriPartial.Authority);
        if (!now.HasValue)
        {
            var utcNow = DateTimeOffset.UtcNow;
            var cacheKey = new VapidJwtCacheKey(audience, subject, publicKeyBase64Url);
            if (VapidJwtCache.TryGetValue(cacheKey, out var cached) && utcNow < cached.RefreshAfterUtc)
            {
                return cached.Jwt;
            }

            var signed = SignVapidJwt(audience, subject, publicKeyBase64Url, privateKeyBase64Url, utcNow);
            if (VapidJwtCache.Count >= MaxVapidJwtCacheEntries)
            {
                VapidJwtCache.Clear();
            }

            VapidJwtCache[cacheKey] = new CachedVapidJwt(signed, utcNow.Add(VapidJwtCacheTtl));
            return signed;
        }

        return SignVapidJwt(audience, subject, publicKeyBase64Url, privateKeyBase64Url, now.Value);
    }

    private static string SignVapidJwt(
        string audience,
        string subject,
        string publicKeyBase64Url,
        string privateKeyBase64Url,
        DateTimeOffset now)
    {
        var pubBytes = FromBase64Url(publicKeyBase64Url);
        var privBytes = FromBase64Url(privateKeyBase64Url);
        var parameters = CreateEcParametersFromKeys(pubBytes, privBytes);

        var exp = now.AddHours(12).ToUnixTimeSeconds();
        var payloadJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            aud = audience,
            exp,
            sub = subject
        });

        var signingInput = $"{ToBase64Url(JwtHeaderBytes)}.{ToBase64Url(payloadJson)}";
        using var ecdsa = ECDsa.Create(parameters);
        var signature = ecdsa.SignData(
            Encoding.ASCII.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        return $"{signingInput}.{ToBase64Url(signature)}";
    }

    public static byte[] EncryptAes128GcmPayload(
        byte[] plaintext,
        string p256dhBase64Url,
        string authBase64Url,
        byte[]? saltOverride = null)
    {
        var uaPublic = FromBase64Url(p256dhBase64Url);
        if (uaPublic.Length != UncompressedP256PointBytes || uaPublic[0] != 0x04)
        {
            throw new CryptographicException("Invalid subscriber P-256 public key (expected 65-byte uncompressed point).");
        }

        var authSecret = FromBase64Url(authBase64Url);
        if (authSecret.Length == 0)
        {
            throw new CryptographicException("Subscriber auth secret cannot be empty.");
        }

        var salt = saltOverride ?? RandomNumberGenerator.GetBytes(SaltBytes);
        if (salt.Length != SaltBytes)
        {
            throw new ArgumentException("Salt must be 16 bytes.", nameof(saltOverride));
        }

        var uaPoint = new ECPoint
        {
            X = uaPublic.AsSpan(1, 32).ToArray(),
            Y = uaPublic.AsSpan(33, 32).ToArray()
        };
        using var uaEcdh = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = uaPoint
        });
        using var asEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var asParams = asEcdh.ExportParameters(includePrivateParameters: false);
        var asPublic = ExportUncompressedPoint(asParams.Q);

        var ecdhSecret = asEcdh.DeriveRawSecretAgreement(uaEcdh.PublicKey);
        var (cek, nonce) = DeriveKeyAndNonce(ecdhSecret, authSecret, salt, uaPublic, asPublic);

        var padded = new byte[plaintext.Length + 1];
        Buffer.BlockCopy(plaintext, 0, padded, 0, plaintext.Length);
        padded[^1] = 0x02; // RFC 8188 final record delimiter

        var ciphertext = new byte[padded.Length];
        var tag = new byte[AuthTagBytes];
        using (var aesGcm = new AesGcm(cek, AuthTagBytes))
        {
            aesGcm.Encrypt(nonce, padded, ciphertext, tag);
        }

        // Header: salt (16) || rs (4, BE) || idlen (1) || keyid/as_public (65)
        var headerLen = SaltBytes + 4 + 1 + UncompressedP256PointBytes;
        var output = new byte[headerLen + ciphertext.Length + AuthTagBytes];
        Buffer.BlockCopy(salt, 0, output, 0, SaltBytes);
        var rsBytes = BitConverter.GetBytes(DefaultRecordSize);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(rsBytes);
        }

        Buffer.BlockCopy(rsBytes, 0, output, SaltBytes, 4);
        output[SaltBytes + 4] = UncompressedP256PointBytes;
        Buffer.BlockCopy(asPublic, 0, output, SaltBytes + 5, UncompressedP256PointBytes);
        Buffer.BlockCopy(ciphertext, 0, output, headerLen, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, output, headerLen + ciphertext.Length, AuthTagBytes);
        return output;
    }

    public static byte[] DecryptAes128GcmPayload(
        byte[] wireBody,
        string subscriberPublicKeyBase64Url,
        string subscriberPrivateKeyBase64Url,
        string authBase64Url)
    {
        var headerLen = SaltBytes + 4 + 1 + UncompressedP256PointBytes;
        if (wireBody.Length <= headerLen + AuthTagBytes)
        {
            throw new CryptographicException("Encrypted Web Push payload is too short.");
        }

        var salt = wireBody.AsSpan(0, SaltBytes).ToArray();
        var idLen = wireBody[SaltBytes + 4];
        if (idLen != UncompressedP256PointBytes)
        {
            throw new CryptographicException("Unexpected ephemeral key length in aes128gcm header.");
        }

        var asPublic = wireBody.AsSpan(SaltBytes + 5, UncompressedP256PointBytes).ToArray();
        var ciphertextLen = wireBody.Length - headerLen - AuthTagBytes;
        var ciphertext = wireBody.AsSpan(headerLen, ciphertextLen);
        var tag = wireBody.AsSpan(headerLen + ciphertextLen, AuthTagBytes);

        var uaPublic = FromBase64Url(subscriberPublicKeyBase64Url);
        var uaPrivate = FromBase64Url(subscriberPrivateKeyBase64Url);
        var authSecret = FromBase64Url(authBase64Url);

        using var uaEcdh = ECDiffieHellman.Create(CreateEcParametersFromKeys(uaPublic, uaPrivate));
        using var asEcdh = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = asPublic.AsSpan(1, 32).ToArray(),
                Y = asPublic.AsSpan(33, 32).ToArray()
            }
        });

        var ecdhSecret = uaEcdh.DeriveRawSecretAgreement(asEcdh.PublicKey);
        var (cek, nonce) = DeriveKeyAndNonce(ecdhSecret, authSecret, salt, uaPublic, asPublic);

        var padded = new byte[ciphertextLen];
        using (var aesGcm = new AesGcm(cek, AuthTagBytes))
        {
            aesGcm.Decrypt(nonce, ciphertext, tag, padded);
        }

        var end = padded.Length - 1;
        while (end >= 0 && padded[end] == 0x00)
        {
            end--;
        }

        if (end < 0 || padded[end] != 0x02)
        {
            throw new CryptographicException("Missing RFC 8188 final record delimiter.");
        }

        return padded.AsSpan(0, end).ToArray();
    }

    private static (byte[] Cek, byte[] Nonce) DeriveKeyAndNonce(
        byte[] ecdhSecret,
        byte[] authSecret,
        byte[] salt,
        byte[] uaPublic,
        byte[] asPublic)
    {
        var keyInfo = new byte[WebPushInfoPrefix.Length + uaPublic.Length + asPublic.Length];
        Buffer.BlockCopy(WebPushInfoPrefix, 0, keyInfo, 0, WebPushInfoPrefix.Length);
        Buffer.BlockCopy(uaPublic, 0, keyInfo, WebPushInfoPrefix.Length, uaPublic.Length);
        Buffer.BlockCopy(asPublic, 0, keyInfo, WebPushInfoPrefix.Length + uaPublic.Length, asPublic.Length);

        var prkKey = HKDF.Extract(HashAlgorithmName.SHA256, ecdhSecret, authSecret);
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);

        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, CekInfo);
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, NonceInfo);
        return (cek, nonce);
    }

    private static ECParameters CreateEcParametersFromKeys(byte[] publicUncompressed, byte[] privateD)
    {
        if (publicUncompressed.Length != UncompressedP256PointBytes || publicUncompressed[0] != 0x04)
        {
            throw new CryptographicException("Invalid P-256 uncompressed public key.");
        }

        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = publicUncompressed.AsSpan(1, 32).ToArray(),
                Y = publicUncompressed.AsSpan(33, 32).ToArray()
            },
            D = PadLeft32(privateD)
        };
    }

    private static byte[] ExportUncompressedPoint(ECPoint q)
    {
        var result = new byte[UncompressedP256PointBytes];
        result[0] = 0x04;
        Buffer.BlockCopy(PadLeft32(q.X!), 0, result, 1, 32);
        Buffer.BlockCopy(PadLeft32(q.Y!), 0, result, 33, 32);
        return result;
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

    public static byte[] FromBase64Url(string input)
    {
        var normalized = input.Trim().Replace('-', '+').Replace('_', '/');
        var mod = normalized.Length % 4;
        if (mod == 2) normalized += "==";
        else if (mod == 3) normalized += "=";
        else if (mod == 1) throw new FormatException("Invalid base64url length.");
        return Convert.FromBase64String(normalized);
    }

    public static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}

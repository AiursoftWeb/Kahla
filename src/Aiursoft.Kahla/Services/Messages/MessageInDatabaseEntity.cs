using System.Text;
using Aiursoft.ArrayDb.ObjectBucket.Abstractions.Attributes;
using Aiursoft.ArrayDb.Partitions;

namespace Aiursoft.Kahla.Services.Messages;

/// <summary>
/// Fixed-layout ArrayDb message record partitioned by ThreadId (PartitionId).
/// Only persisted properties have public getters and setters; helper accessors are methods
/// so ArrayDb's reflection-based binary schema stays immutable and predictable.
/// </summary>
public class MessageInDatabaseEntity : PartitionedBucketEntity<int>
{
    public const int PreviewMaxBytes = 100;
    public const int SenderIdMaxBytes = 64;
    public const int ContentMaxChars = 16384;
    public const int MaxAtsCount = 100;
    public const int AtUserIdMaxChars = 64;

    public Guid MessageId { get; set; }

    [FixedLengthString(BytesLength = SenderIdMaxBytes)]
    public byte[] SenderIdBytes { get; set; } = new byte[SenderIdMaxBytes];

    public DateTime SendTime { get; set; }

    public int Flags { get; set; }

    [FixedLengthString(BytesLength = PreviewMaxBytes)]
    public byte[] PreviewBytes { get; set; } = new byte[PreviewMaxBytes];

    public string Content { get; set; } = string.Empty;

    public string AtsStored { get; set; } = string.Empty;

    public string GetSenderId() => DecodeZeroPaddedUtf8(SenderIdBytes);

    public string GetPreview() => DecodeZeroPaddedUtf8(PreviewBytes);

    public DateTime GetSendTimeUtc() => DateTime.SpecifyKind(SendTime, DateTimeKind.Utc);

    public List<string> GetAts()
    {
        if (string.IsNullOrEmpty(AtsStored))
        {
            return [];
        }

        return AtsStored
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }

    public static byte[] EncodeSenderId(string senderId)
    {
        var bytes = Encoding.UTF8.GetBytes(senderId);
        if (bytes.Length == 0 || bytes.Length > SenderIdMaxBytes)
        {
            throw new ArgumentException($"SenderId UTF-8 byte length must be between 1 and {SenderIdMaxBytes}.", nameof(senderId));
        }

        var result = new byte[SenderIdMaxBytes];
        Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
        return result;
    }

    /// <summary>
    /// Truncates a preview string cleanly on Unicode scalar (Rune) boundaries so multi-byte
    /// UTF-8 sequences (CJK, emoji) are never split mid-character.
    /// </summary>
    public static byte[] EncodePreview(string? input)
    {
        var result = new byte[PreviewMaxBytes];
        if (string.IsNullOrWhiteSpace(input))
        {
            return result;
        }

        var trimmed = input.Trim();
        var written = 0;
        var previousWasSpace = false;
        Span<byte> runeBuf = stackalloc byte[4];

        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (rune.Value == 0)
            {
                continue;
            }

            var normalized = rune.Value is '\r' or '\n' or '\t' ? new Rune(' ') : rune;
            if (normalized.Value == ' ')
            {
                if (previousWasSpace)
                {
                    continue;
                }

                previousWasSpace = true;
            }
            else
            {
                previousWasSpace = false;
            }

            var len = normalized.EncodeToUtf8(runeBuf);
            if (written + len > PreviewMaxBytes)
            {
                break;
            }

            runeBuf[..len].CopyTo(result.AsSpan(written, len));
            written += len;
        }

        return result;
    }

    public static string EncodeAts(IReadOnlyList<string>? ats)
    {
        if (ats == null || ats.Count == 0)
        {
            return string.Empty;
        }

        return string.Join('\n', ats);
    }

    public static string DecodeZeroPaddedUtf8(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0)
        {
            return string.Empty;
        }

        var len = bytes.Length;
        while (len > 0 && bytes[len - 1] == 0)
        {
            len--;
        }

        return len == 0 ? string.Empty : Encoding.UTF8.GetString(bytes, 0, len);
    }
}

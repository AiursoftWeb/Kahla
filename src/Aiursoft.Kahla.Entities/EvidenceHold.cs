using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class EvidenceHold
{
    [Key]
    public int Id { get; init; }

    public required int ReportId { get; init; }

    [JsonIgnore]
    [ForeignKey(nameof(ReportId))]
    [NotNull]
    public Report? Report { get; init; }

    [MaxLength(512)]
    public required string OriginalAttachmentPath { get; init; }

    [MaxLength(512)]
    public required string QuarantinedPath { get; init; }

    [MaxLength(64)]
    public required string Sha256Hash { get; init; }

    public long FileSizeBytes { get; init; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    public DateTime ExpiresAtUtc { get; set; } = DateTime.UtcNow.AddDays(180);

    public bool LegalHold { get; set; }

    /// <summary>
    /// Moderator user ID who placed the hold; null when triggered by automated enforcement.
    /// </summary>
    [MaxLength(64)]
    public string? CreatedByUserId { get; init; }
}

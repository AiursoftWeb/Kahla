using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class BannedOidcSubject
{
    [Key]
    public int Id { get; init; }

    /// <summary>
    /// Salted SHA-256 hex digest of ServerPepper + ":" + LoginProvider + ":" + ProviderKey.
    /// Stores no plaintext PII.
    /// </summary>
    [MaxLength(128)]
    public required string SubjectHash { get; init; }

    [MaxLength(128)]
    public required string ReasonCategory { get; set; }

    /// <summary>
    /// Optional moderator detail explaining the suspension; null when only category is recorded.
    /// </summary>
    [MaxLength(500)]
    public string? ReasonDetail { get; set; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Null indicates a permanent ban.
    /// </summary>
    public DateTime? ExpiresAtUtc { get; set; }

    /// <summary>
    /// Optional originating abuse report ID; null when banned directly by an administrator.
    /// </summary>
    public int? RelatedReportId { get; set; }

    [JsonIgnore]
    [ForeignKey(nameof(RelatedReportId))]
    public Report? RelatedReport { get; init; }
}

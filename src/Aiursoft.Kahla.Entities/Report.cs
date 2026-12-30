using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Aiursoft.Kahla.SDK.Models;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class Report
{
    [Key]
    public int Id { get; init; }

    /// <summary>
    /// Null when the reporting user later deleted their account; immutable snapshot remains in <see cref="TriggerUserIdSnapshot"/>.
    /// </summary>
    [MaxLength(64)]
    public string? TriggerId { get; set; }

    [JsonIgnore]
    [ForeignKey(nameof(TriggerId))]
    public User? Trigger { get; init; }

    /// <summary>
    /// Null when the reported user later deleted their account; immutable snapshot remains in <see cref="TargetUserIdSnapshot"/>.
    /// </summary>
    [MaxLength(64)]
    public string? TargetId { get; set; }

    [JsonIgnore]
    [ForeignKey(nameof(TargetId))]
    public User? Target { get; init; }

    [MaxLength(256)]
    public string TriggerUserIdSnapshot { get; init; } = string.Empty;

    [MaxLength(256)]
    public string TargetUserIdSnapshot { get; init; } = string.Empty;

    /// <summary>
    /// Salted SHA-256 hash of the reported user's external OIDC subject captured at report time; null when local-only.
    /// </summary>
    [MaxLength(128)]
    public string? TargetOidcSubHashSnapshot { get; init; }

    /// <summary>
    /// Null when the report does not target a specific thread or the thread was later dissolved.
    /// </summary>
    public int? TargetThreadId { get; init; }

    [JsonIgnore]
    [ForeignKey(nameof(TargetThreadId))]
    public ChatThread? TargetThread { get; init; }

    /// <summary>
    /// Optional 0-based ArrayDb message offset inside the reported thread; null when not targeting a specific message.
    /// </summary>
    public int? TargetMessageOffset { get; init; }

    /// <summary>
    /// Optional Vault relative path of the reported attachment; null when no attachment was referenced.
    /// </summary>
    [MaxLength(512)]
    public string? TargetAttachmentPathSnapshot { get; init; }

    [MaxLength(500)]
    public required string Reason { get; init; }

    public ReportStatus Status { get; set; } = ReportStatus.Pending;

    public bool LegalHold { get; set; }

    public DateTime ReportTime { get; init; } = DateTime.UtcNow;

    public DateTime RetentionUntilUtc { get; set; } = DateTime.UtcNow.AddDays(180);

    /// <summary>
    /// Moderator disposition reason recorded upon resolution or dismissal (DSA Art. 17). Null until reviewed.
    /// </summary>
    [MaxLength(2000)]
    public string? ResolutionNotes { get; set; }

    [JsonIgnore]
    [InverseProperty(nameof(EvidenceHold.Report))]
    public IEnumerable<EvidenceHold> EvidenceHolds { get; init; } = new List<EvidenceHold>();
}

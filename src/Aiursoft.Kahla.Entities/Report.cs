using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Aiursoft.Kahla.SDK.Models;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public class Report
{
    [Key]
    public int Id { get; init; }

    [MaxLength(64)]
    public required string TriggerId { get; init; }

    [ForeignKey(nameof(TriggerId))]
    [NotNull]
    public User? Trigger { get; init; }

    [MaxLength(64)]
    public required string TargetId { get; init; }

    [ForeignKey(nameof(TargetId))]
    [NotNull]
    public User? Target { get; init; }

    public int? TargetThreadId { get; init; }

    [ForeignKey(nameof(TargetThreadId))]
    public ChatThread? TargetThread { get; init; }

    [MaxLength(500)]
    public required string Reason { get; init; }

    public ReportStatus Status { get; set; } = ReportStatus.Pending;

    public DateTime ReportTime { get; init; } = DateTime.UtcNow;
}

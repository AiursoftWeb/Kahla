using Aiursoft.Kahla.SDK.Models;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.Kahla.Models.ReportsViewModels;

public class ReportItemViewModel
{
    public int Id { get; init; }
    public required string TriggerId { get; init; }
    public required string TriggerDisplayName { get; init; }
    public required string TriggerEmail { get; init; }
    public required string TargetId { get; init; }
    public required string TargetDisplayName { get; init; }
    public required string TargetEmail { get; init; }
    public int? TargetThreadId { get; init; }
    public string? TargetThreadName { get; init; }
    public string? TargetAttachmentPathSnapshot { get; init; }
    public required string Reason { get; init; }
    public ReportStatus Status { get; init; }
    public bool LegalHold { get; init; }
    public string? ResolutionNotes { get; init; }
    public DateTime ReportTime { get; init; }
    public DateTime RetentionUntilUtc { get; init; }
    public List<int> EvidenceHoldIds { get; init; } = [];
}

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "Abuse Reports";
    }

    public string Filter { get; init; } = "pending";
    public int PendingCount { get; init; }
    public int ResolvedCount { get; init; }
    public int DismissedCount { get; init; }
    public int TotalCount { get; init; }
    public int FilteredCount { get; init; }
    public int CurrentPage { get; init; } = 1;
    public int TotalPages { get; init; } = 1;
    public List<ReportItemViewModel> Reports { get; init; } = [];
}

using Aiursoft.UiStack.Layout;

namespace Aiursoft.Kahla.Models.DashboardViewModels;

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "Dashboard";
    }

    public bool ShowAdminMetrics { get; init; }
    public int TotalUsers { get; init; }
    public int TotalThreads { get; init; }
    public int PendingReports { get; init; }
    public int ActiveArrayDbPartitions { get; init; }
    public bool CanModerateReports { get; init; }
    public bool CanManageThreads { get; init; }
}

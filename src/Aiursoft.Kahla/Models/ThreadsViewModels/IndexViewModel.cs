using Aiursoft.UiStack.Layout;

namespace Aiursoft.Kahla.Models.ThreadsViewModels;

public class ThreadItemViewModel
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string IconFilePath { get; init; }
    public bool IsDirectMessage { get; init; }
    public string? OwnerDisplayName { get; init; }
    public string? OwnerEmail { get; init; }
    public int MemberCount { get; init; }
    public int? MessageCount { get; init; }
    public DateTime? LastMessageTime { get; init; }
    public bool AllowDirectJoinWithoutInvitation { get; init; }
    public bool AllowSearchByName { get; init; }
    public bool AllowMemberSoftInvitation { get; init; }
    public bool AllowMembersSendMessages { get; init; }
    public bool AllowMembersEnlistAllMembers { get; init; }
    public DateTime CreateTime { get; init; }
}

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "Chat Threads";
    }

    public string? Query { get; init; }
    public string Kind { get; init; } = "all";
    public int TotalCount { get; init; }
    public int GroupCount { get; init; }
    public int DirectCount { get; init; }
    public int FilteredCount { get; init; }
    public int CurrentPage { get; init; } = 1;
    public int TotalPages { get; init; } = 1;
    public List<ThreadItemViewModel> Threads { get; init; } = [];
}

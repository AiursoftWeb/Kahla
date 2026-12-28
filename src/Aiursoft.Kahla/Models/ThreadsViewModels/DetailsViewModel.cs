using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.Kahla.Models.ThreadsViewModels;

public class ThreadMemberRow
{
    public required string UserId { get; init; }
    public required string DisplayName { get; init; }
    public required string UserName { get; init; }
    public required string Email { get; init; }
    public required string AvatarRelativePath { get; init; }
    public UserThreadRole Role { get; init; }
    public bool IsOwner { get; init; }
    public bool Banned { get; init; }
    public DateTime JoinTime { get; init; }
}

public class DetailsViewModel : UiStackLayoutViewModel
{
    public DetailsViewModel()
    {
        PageTitle = "Thread Details";
    }

    public required ChatThread Thread { get; init; }
    public int MemberCount { get; init; }
    public int MembersCurrentPage { get; init; } = 1;
    public int MembersTotalPages { get; init; } = 1;
    public int MessageCount { get; init; }
    public DateTime? LastMessageTime { get; init; }
    public List<ThreadMemberRow> Members { get; init; } = [];
    public int RelatedReportsCount { get; init; }
}

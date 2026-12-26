using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.Kahla.SDK.Models.ViewModels;

public class UserPublicView
{
    public required string Id { get; init; }
    public required string UserName { get; init; }
    public required string DisplayName { get; init; }
    public string? Bio { get; init; }
    public required string AvatarRelativePath { get; init; }
    public required string AvatarUrl { get; init; }
    public DateTime CreationTime { get; init; }
    public bool? IsOnline { get; init; }
}

public class UserPreferencesView : AiurResponse
{
    public string? Bio { get; init; }
    public int ThemeId { get; init; }
    public bool AllowHardInvitation { get; init; }
    public bool AllowSearchByName { get; init; }
    public bool EnableEmailNotification { get; init; }
    public bool EnableEnterToSendMessage { get; init; }
    public bool EnableHideMyOnlineStatus { get; init; }
}

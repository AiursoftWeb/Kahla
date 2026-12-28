namespace Aiursoft.Kahla.Models.AppViewModels;

public sealed class AppShellViewModel
{
    public required string HeadAssetsHtml { get; init; }
    public required string BodyAssetsHtml { get; init; }
    public required string ProjectName { get; init; }
    public required string CurrentCulture { get; init; }
}

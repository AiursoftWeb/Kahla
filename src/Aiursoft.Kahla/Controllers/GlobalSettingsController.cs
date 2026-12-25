using Aiursoft.Kahla.Authorization;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Models.GlobalSettingsViewModels;
using Aiursoft.Kahla.Models;
using Aiursoft.Kahla.Services;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.Kahla.Controllers;

[Authorize(Policy = AppPermissionNames.CanManageGlobalSettings)]
[LimitPerMin]
public class GlobalSettingsController(GlobalSettingsService settingsService) : Controller
{
    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 9999,
        CascadedLinksGroupName = "System",
        CascadedLinksIcon = "settings",
        CascadedLinksOrder = 9999,
        LinkText = "Global Settings",
        LinkOrder = 1)]
    public async Task<IActionResult> Index()
    {
        var model = new IndexViewModel();
        foreach (var definition in SettingsMap.Definitions)
        {
            var value = await settingsService.GetSettingValueAsync(definition.Key);
            model.Settings.Add(new SettingViewModel
            {
                Key = definition.Key,
                Name = definition.Name,
                Description = definition.Description,
                Type = definition.Type,
                DefaultValue = definition.DefaultValue,
                ChoiceOptions = definition.ChoiceOptions,
                // Secrets must never be sent back to the browser after they are saved.
                Value = definition.Type == SettingType.Secret ? string.Empty : value,
                IsConfigured = !string.IsNullOrWhiteSpace(value),
                IsOverriddenByConfig = settingsService.IsOverriddenByConfig(definition.Key),
                // File upload settings
                Subfolder = definition.Subfolder,
                AllowedExtensions = definition.AllowedExtensions,
                MaxSizeInMb = definition.MaxSizeInMb
            });
        }
        return this.StackView(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(EditViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return RedirectToAction(nameof(Index));
        }

        try
        {
            await settingsService.UpdateSettingAsync(model.Key, model.Value ?? string.Empty);
        }
        catch (InvalidOperationException e)
        {
            ModelState.AddModelError(string.Empty, e.Message);
            return RedirectToAction(nameof(Index));
        }

        return RedirectToAction(nameof(Index));
    }
}

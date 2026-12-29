using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public partial class KahlaThemeConsistencyTests
{
    private static readonly string[] PaletteOrder =
    [
        "kahla",
        "sakura",
        "violet",
        "communist",
        "grass",
        "yellow"
    ];

    [GeneratedRegex(@"\.theme-(?<key>[a-z]+)-(?<mode>light|dark)\s*\{[^}]*--header-bg:\s*linear-gradient\(\s*to bottom\s*,\s*(?<top>#[0-9a-fA-F]{6})\b", RegexOptions.Singleline)]
    private static partial Regex StylesHeaderTopRegex();

    [GeneratedRegex(@"key:\s*'(?<key>[a-z]+)'[^}]*themeColor:\s*'(?<light>#[0-9a-fA-F]{6})'[^}]*darkThemeColor:\s*'(?<dark>#[0-9a-fA-F]{6})'", RegexOptions.Singleline)]
    private static partial Regex ThemesTsPaletteRegex();

    [GeneratedRegex(@"var\s+lightColors\s*=\s*\[(?<items>[^\]]+)\]")]
    private static partial Regex ThemeInitLightColorsRegex();

    [GeneratedRegex(@"var\s+darkColors\s*=\s*\[(?<items>[^\]]+)\]")]
    private static partial Regex ThemeInitDarkColorsRegex();

    [GeneratedRegex(@"#[0-9a-fA-F]{6}")]
    private static partial Regex HexColorRegex();

    [TestMethod]
    public async Task All12ThemesKeepMetaThemeColorAlignedWithHeaderTopStopAndNeutralManifest()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aiursoft.Kahla.sln")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Could not locate repository root containing Aiursoft.Kahla.sln.");

        var frontendRoot = Path.Combine(dir.FullName, "src", "Aiursoft.Kahla.Frontend");
        var stylesText = await File.ReadAllTextAsync(Path.Combine(frontendRoot, "src", "styles.css"));
        var themesTsText = await File.ReadAllTextAsync(Path.Combine(frontendRoot, "src", "app", "core", "theme", "kahla-themes.ts"));
        var themeInitText = await File.ReadAllTextAsync(Path.Combine(frontendRoot, "public", "theme-init.js"));
        var manifestText = await File.ReadAllTextAsync(Path.Combine(frontendRoot, "public", "manifest.webmanifest"));

        var cssTopStops = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in StylesHeaderTopRegex().Matches(stylesText))
        {
            var cssKey = $"{match.Groups["key"].Value}-{match.Groups["mode"].Value}";
            cssTopStops[cssKey] = match.Groups["top"].Value.ToLowerInvariant();
        }
        Assert.HasCount(12, cssTopStops, "Expected 12 concrete themes (6 palettes x light/dark) in styles.css.");

        var tsPalettes = new Dictionary<string, (string Light, string Dark)>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in ThemesTsPaletteRegex().Matches(themesTsText))
        {
            tsPalettes[match.Groups["key"].Value] = (
                match.Groups["light"].Value.ToLowerInvariant(),
                match.Groups["dark"].Value.ToLowerInvariant());
        }
        Assert.HasCount(6, tsPalettes, "Expected 6 palettes in kahla-themes.ts.");

        var lightInitMatch = ThemeInitLightColorsRegex().Match(themeInitText);
        var darkInitMatch = ThemeInitDarkColorsRegex().Match(themeInitText);
        Assert.IsTrue(lightInitMatch.Success, "Missing lightColors array in theme-init.js.");
        Assert.IsTrue(darkInitMatch.Success, "Missing darkColors array in theme-init.js.");

        var lightInitColors = HexColorRegex().Matches(lightInitMatch.Groups["items"].Value)
            .Select(m => m.Value.ToLowerInvariant())
            .ToList();
        var darkInitColors = HexColorRegex().Matches(darkInitMatch.Groups["items"].Value)
            .Select(m => m.Value.ToLowerInvariant())
            .ToList();
        Assert.HasCount(PaletteOrder.Length, lightInitColors);
        Assert.HasCount(PaletteOrder.Length, darkInitColors);

        for (var i = 0; i < PaletteOrder.Length; i++)
        {
            var key = PaletteOrder[i];
            var expectedLight = cssTopStops[$"{key}-light"];
            var expectedDark = cssTopStops[$"{key}-dark"];
            var (tsLight, tsDark) = tsPalettes[key];

            Assert.AreEqual(expectedLight, tsLight, $"kahla-themes.ts light themeColor mismatch for '{key}'.");
            Assert.AreEqual(expectedDark, tsDark, $"kahla-themes.ts dark themeColor mismatch for '{key}'.");
            Assert.AreEqual(expectedLight, lightInitColors[i], $"theme-init.js lightColors[{i}] mismatch for '{key}'.");
            Assert.AreEqual(expectedDark, darkInitColors[i], $"theme-init.js darkColors[{i}] mismatch for '{key}'.");
        }

        using var manifestDoc = JsonDocument.Parse(manifestText);
        var backgroundColor = manifestDoc.RootElement.GetProperty("background_color").GetString();
        var manifestThemeColor = manifestDoc.RootElement.GetProperty("theme_color").GetString();
        Assert.AreEqual("#2c3e50", backgroundColor);
        Assert.AreEqual(backgroundColor, manifestThemeColor,
            "manifest.webmanifest theme_color should stay neutral dark slate to avoid clashing on Android WebAPK bottom nav bars across themes.");
    }
}

using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Aiursoft.Kahla.Tests;

[TestClass]
public class LocalizationQualityTests
{
    private static readonly string[] CheckedHtmlTags =
    [
        "<span", "</span>", "<a ", "</a>", "<strong", "</strong>", "<code", "</code>"
    ];

    private static readonly Regex PlaceholderRegex = new(@"\{\d+\}", RegexOptions.Compiled);
    private static readonly Regex KanaRegex = new(@"[\u3040-\u30ff]", RegexOptions.Compiled);
    private static readonly Regex HangulRegex = new(@"[\uac00-\ud7af\u1100-\u11ff\u3130-\u318f]", RegexOptions.Compiled);
    private static readonly Regex CjkRegex = new(@"[\u4e00-\u9fff]", RegexOptions.Compiled);
    private static readonly Regex CyrillicRegex = new(@"[\u0400-\u04ff]", RegexOptions.Compiled);
    private static readonly Regex ArabicRegex = new(@"[\u0600-\u06ff]", RegexOptions.Compiled);
    private static readonly Regex ThaiRegex = new(@"[\u0e00-\u0e7f]", RegexOptions.Compiled);
    private static readonly Regex DevanagariRegex = new(@"[\u0900-\u097f]", RegexOptions.Compiled);
    private static readonly Regex GreekRegex = new(@"[\u0370-\u03ff]", RegexOptions.Compiled);
    private static readonly Regex SimplifiedOnlyForJaRegex = new(@"[们这为从个时发对说还给进让无经种题该应驱软网码证统备设启检认闭仅虽并录盘]", RegexOptions.Compiled);
    private static readonly Regex SimplifiedOnlyForTcRegex = new(@"[们这为从个时发对会说还给进让将无经种题该应驱软网码证统备设启检认闭仅虽并录盘装随处键]", RegexOptions.Compiled);
    private static readonly Regex LatinNonLatinMixedRegex = new(
        @"[A-Za-z][\u0370-\u03ff\u0400-\u04ff\u0621-\u064a\u0900-\u0963\u0966-\u097f\u0e00-\u0e7f\u3040-\u30ff\u4e00-\u9fff\uac00-\ud7af]|[\u0370-\u03ff\u0400-\u04ff\u0621-\u064a\u0900-\u0963\u0966-\u097f\u0e00-\u0e7f\u3040-\u30ff\u4e00-\u9fff\uac00-\ud7af][A-Za-z]",
        RegexOptions.Compiled);
    private static readonly Regex ShadowedLocalizerRegex = new(
        @"^\s*@inject\s+(?:Microsoft\.AspNetCore\.Mvc\.Localization\.)?IViewLocalizer\s+Localizer\b",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Dictionary<string, (Regex Pattern, string Reason)[]> ForbiddenPatternsByCulture = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh-HK"] =
        [
            (new Regex(@"[喺嘅嚟啲咗唔咩咁嘢冇乜佢撳]|呢[個啲樣度位]|嗰[個啲樣度]|點樣|點解|邊度|鍾意|睇落|同埋|係咪|唔使畀|返嚟|我哋", RegexOptions.Compiled),
                "Colloquial spoken Cantonese particle in formal Hong Kong written Chinese")
        ],
        ["de-DE"] =
        [
            (new Regex(@"Datenschutzschutz|Internfreundlich|Wert liefern starten", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known AI garbled compound or broken machine-translated German copy")
        ],
        ["da-DK"] =
        [
            (new Regex(@"Kønsnavn|hammeren og neglene|Projekttast|privatlivsskyld|databasetryg|genoverwriter|Opdriftsudførelse", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation in Danish copy")
        ],
        ["sv-SE"] =
        [
            (new Regex(@"hammaren och naglarna|OpenID-rullor|Felfkod|profihantering|integrerationstester", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation or typo in Swedish copy")
        ],
        ["nl-NL"] =
        [
            (new Regex(@"Baantje-ID|Ingeconfigureerd|K8s / Swarm-klant|Ontwikkelaarsexperientie|Kruisplatform", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation or non-word in Dutch copy")
        ],
        ["pt-PT"] =
        [
            (new Regex(@"\bEnforcado\b|em metal nu|impulsada|Porto Local|estágiarios", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation or foreign leak in European Portuguese copy")
        ],
        ["ro-RO"] =
        [
            (new Regex(@"Portocală de Calitate|Platform Cruce|Supravățuiri|Oferește|\bSchemen\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation, non-word, or German leak in Romanian copy")
        ],
        ["el-GR"] =
        [
            (new Regex(@"Ημικυκλικές|ποδόσκαλο|ποδοσκαλο|ναβιγατόρια|Δοκερισμένο|Αποσπασματική Αποσπασματική", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI hallucination or non-word in Greek copy")
        ],
        ["fi-FI"] =
        [
            (new Regex(@"\bVaatteet\b|Docker-keittävä|Tule ja unohda|Saatonta|lisäpainauteen|luotettavistaa|opiskelijavalmistukselle", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation or non-word in Finnish copy")
        ],
        ["hi-IN"] =
        [
            (new Regex(@"हथौड़ा और मीन|भूमि में उपयोगकर्ता|भूमि पहचान|भूमि का नाम|कृषित Docker|आ interनल", RegexOptions.Compiled),
                "Known catastrophic AI mistranslation or cross-script corruption in Hindi copy")
        ],
        ["ar-SA"] =
        [
            (new Regex(@"والقدم|خدمات\.AddBackgroundJob|لDeployment|جيثب", RegexOptions.Compiled),
                "Known catastrophic AI mistranslation, code identifier corruption, or English leak in Arabic copy")
        ],
        ["ja-JP"] =
        [
            (new Regex(@"Spatie などの必要なし|危険地帯", RegexOptions.Compiled),
                "Known inverted meaning or literal mistranslation in Japanese copy")
        ],
        ["ko-KR"] =
        [
            (new Regex(@"읽기 전용 프로브|허용되지 않는 린트|라인트 체크|귀속 URL", RegexOptions.Compiled),
                "Known inverted meaning or mistranslation in Korean copy")
        ],
        ["th-TH"] =
        [
            (new Regex(@"เบアメทัล|การย้ายถิ่นฐาน|การฉีดกำหนดการ|เป็นภาษา 28 ภาษา", RegexOptions.Compiled),
                "Known cross-script leak or catastrophic mistranslation in Thai copy")
        ],
        ["hr-HR"] =
        [
            (new Regex(@"čekić i nokte|prednjoj postaji|Odgovorni dizajn|Obradujte redovite|zamajavilo|razvojara|poduzećk|Poduzećn", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation or non-word in Croatian copy")
        ],
        ["pl-PL"] =
        [
            (new Regex(@"rozliczanie tras|Pełna stosowalność|Streści testy|Uruchomnik|Dockerowany|Dockerizowany|\bRôle\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
                "Known catastrophic AI mistranslation, non-word, or French leak in Polish copy")
        ]
    };

    private static string FindWebProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Aiursoft.Kahla");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate src/Aiursoft.Kahla.");
    }

    private static string FindResourcesRoot() => Path.Combine(FindWebProjectRoot(), "Resources");

    private static string? ExtractCultureFromPath(string filePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        var lastDot = fileName.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= fileName.Length - 1)
        {
            return null;
        }

        return fileName[(lastDot + 1)..];
    }

    private static IEnumerable<(string FilePath, string RelativePath, string Culture, List<(string Key, string Value)> Entries)> EnumerateAllResx()
    {
        var root = FindResourcesRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.resx", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            var culture = ExtractCultureFromPath(file);
            if (string.IsNullOrEmpty(culture))
            {
                continue;
            }

            var doc = XDocument.Load(file);
            var entries = doc.Root?
                .Elements("data")
                .Select(d => (
                    Key: d.Attribute("name")?.Value ?? string.Empty,
                    Value: d.Element("value")?.Value ?? string.Empty))
                .ToList() ?? [];

            yield return (file, Path.GetRelativePath(root, file), culture, entries);
        }
    }

    [TestMethod]
    public void AllResxFilesAreValidXmlWithNoDuplicateOrEmptyKeys()
    {
        var errors = new List<string>();
        var totalFiles = 0;

        foreach (var (_, relativePath, _, entries) in EnumerateAllResx())
        {
            totalFiles++;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (key, value) in entries)
            {
                if (string.IsNullOrEmpty(key))
                {
                    errors.Add($"{relativePath}: empty <data name>");
                    continue;
                }

                if (!seen.Add(key))
                {
                    errors.Add($"{relativePath}: duplicate key '{key}'");
                }

                if (string.IsNullOrWhiteSpace(value))
                {
                    errors.Add($"{relativePath}: empty value for key '{key}'");
                }
            }
        }

        Assert.IsGreaterThan(1000, totalFiles, "Expected to scan all Kahla .resx files.");
        Assert.IsEmpty(errors, "Invalid .resx entries found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesHaveNoCaseInsensitiveDuplicateKeys()
    {
        var errors = new List<string>();

        foreach (var (_, relativePath, _, entries) in EnumerateAllResx())
        {
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, _) in entries)
            {
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (seen.TryGetValue(key, out var existing) && !string.Equals(existing, key, StringComparison.Ordinal))
                {
                    errors.Add($"{relativePath}: case-only duplicate keys '{existing}' vs '{key}'");
                }
                else
                {
                    seen[key] = key;
                }
            }
        }

        Assert.IsEmpty(errors, "Case-only duplicate .resx keys found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesPreservePlaceholdersAndHtmlTags()
    {
        var errors = new List<string>();

        foreach (var (_, relativePath, _, entries) in EnumerateAllResx())
        {
            foreach (var (key, value) in entries)
            {
                var keyPlaceholders = PlaceholderRegex.Matches(key).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                var valPlaceholders = PlaceholderRegex.Matches(value).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                if (!keyPlaceholders.SequenceEqual(valPlaceholders))
                {
                    errors.Add($"{relativePath}: placeholder mismatch for '{key}' => '{value}'");
                }

                foreach (var tag in CheckedHtmlTags)
                {
                    var keyCount = CountOccurrences(key, tag);
                    var valCount = CountOccurrences(value, tag);
                    if (keyCount != valCount)
                    {
                        errors.Add($"{relativePath}: HTML tag '{tag}' count mismatch for '{key}' => '{value}'");
                    }
                }
            }
        }

        Assert.IsEmpty(errors, "Placeholder or HTML tag mismatches found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesHaveNoCrossScriptLeaks()
    {
        var errors = new List<string>();

        foreach (var (_, relativePath, culture, entries) in EnumerateAllResx())
        {
            foreach (var (key, value) in entries)
            {
                if (!culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                    && !culture.Equals("ja-JP", StringComparison.OrdinalIgnoreCase)
                    && !culture.Equals("ko-KR", StringComparison.OrdinalIgnoreCase)
                    && CjkRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: CJK leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ja-JP", StringComparison.OrdinalIgnoreCase) && KanaRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Kana leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ko-KR", StringComparison.OrdinalIgnoreCase) && HangulRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Hangul leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ru-RU", StringComparison.OrdinalIgnoreCase)
                    && !culture.Equals("uk-UA", StringComparison.OrdinalIgnoreCase)
                    && CyrillicRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Cyrillic leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("ar-SA", StringComparison.OrdinalIgnoreCase) && ArabicRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Arabic leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("th-TH", StringComparison.OrdinalIgnoreCase) && ThaiRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Thai leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("hi-IN", StringComparison.OrdinalIgnoreCase) && DevanagariRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Devanagari leak in '{key}' => '{value}'");
                }

                if (!culture.Equals("el-GR", StringComparison.OrdinalIgnoreCase) && GreekRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Greek leak in '{key}' => '{value}'");
                }

                if ((culture.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)
                     || culture.Equals("zh-HK", StringComparison.OrdinalIgnoreCase))
                    && SimplifiedOnlyForTcRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Simplified Chinese character in '{key}' => '{value}'");
                }

                if (culture.Equals("ja-JP", StringComparison.OrdinalIgnoreCase)
                    && SimplifiedOnlyForJaRegex.IsMatch(value))
                {
                    errors.Add($"{relativePath} [{culture}]: Simplified Chinese character in Japanese '{key}' => '{value}'");
                }
            }
        }

        Assert.IsEmpty(errors, "Cross-script leaks found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesHaveZeroIntraWordMixedScriptTokens()
    {
        var errors = new List<string>();
        var spacingOptionalCultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "zh-CN", "zh-TW", "zh-HK", "ja-JP", "ko-KR", "th-TH"
        };

        foreach (var (_, relativePath, culture, entries) in EnumerateAllResx())
        {
            if (spacingOptionalCultures.Contains(culture))
            {
                continue;
            }

            foreach (var (key, value) in entries)
            {
                var normalized = culture.Equals("ar-SA", StringComparison.OrdinalIgnoreCase)
                    ? Regex.Replace(value, @"(^|\s)و(?=[A-Za-z])", "$1")
                    : value;

                if (LatinNonLatinMixedRegex.IsMatch(normalized))
                {
                    errors.Add($"{relativePath} [{culture}]: intra-word mixed script in '{key}' => '{value}'");
                }
            }
        }

        Assert.IsEmpty(errors, "Intra-word mixed-script tokens found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllResxFilesHaveNoKnownCatastrophicMistranslationsOrCantoneseColloquialisms()
    {
        var errors = new List<string>();

        foreach (var (_, relativePath, culture, entries) in EnumerateAllResx())
        {
            if (!ForbiddenPatternsByCulture.TryGetValue(culture, out var rules))
            {
                continue;
            }

            foreach (var (key, value) in entries)
            {
                foreach (var (pattern, reason) in rules)
                {
                    if (pattern.IsMatch(value))
                    {
                        errors.Add($"{relativePath} [{culture}]: {reason} in '{key}' => '{value}'");
                    }
                }
            }
        }

        Assert.IsEmpty(errors, "Forbidden translation patterns found:\n" + string.Join("\n", errors.Take(30)));
    }

    [TestMethod]
    public void AllRazorViewsDoNotShadowGlobalViewLocalizer()
    {
        var viewsRoot = Path.Combine(FindWebProjectRoot(), "Views");
        var errors = new List<string>();

        foreach (var file in Directory.EnumerateFiles(viewsRoot, "*.cshtml", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (Path.GetFileName(file).Equals("_ViewImports.cshtml", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = File.ReadAllText(file);
            if (ShadowedLocalizerRegex.IsMatch(content))
            {
                errors.Add(Path.GetRelativePath(viewsRoot, file));
            }
        }

        Assert.IsEmpty(errors, "Razor views must not shadow _ViewImports IViewLocalizer:\n" + string.Join("\n", errors));
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}

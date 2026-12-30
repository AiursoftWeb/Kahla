using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.Kahla.Services;

public sealed record AppShellAssets(
    string HeadAssetsHtml,
    string BodyAssetsHtml,
    IReadOnlyList<string> InlineScriptCspHashes);

/// <summary>
/// Extracts Angular-emitted asset tags (inline critical CSS, hashed stylesheets, module scripts,
/// and Beasties activation script) from the compiled <c>wwwroot/app/index.html</c> without relying
/// on HTML comments, caching the parsed result by file path and last-write timestamp.
/// </summary>
public sealed partial class AppShellAssetService(IWebHostEnvironment environment) : ISingletonDependency
{
    [GeneratedRegex(@"<script(?![^>]*\bsrc\s*=)[^>]*>(?<body>[\s\S]*?)</script>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineScriptRegex();
    private sealed record CachedAssets(string IndexPath, DateTime LastWriteUtc, AppShellAssets Assets);

    private volatile CachedAssets? _cache;

    public AppShellAssets? TryGetAssets()
    {
        var indexPath = ResolveIndexPath();
        if (!File.Exists(indexPath))
        {
            return null;
        }

        var lastWriteUtc = File.GetLastWriteTimeUtc(indexPath);
        var snapshot = _cache;
        if (snapshot != null &&
            string.Equals(snapshot.IndexPath, indexPath, StringComparison.Ordinal) &&
            snapshot.LastWriteUtc == lastWriteUtc)
        {
            return snapshot.Assets;
        }

        var html = File.ReadAllText(indexPath);
        var parsed = ParseAssets(html);
        if (parsed == null)
        {
            return null;
        }

        _cache = new CachedAssets(indexPath, lastWriteUtc, parsed);
        return parsed;
    }

    private string ResolveIndexPath()
    {
        var webRoot = environment.WebRootPath;
        return !string.IsNullOrWhiteSpace(webRoot)
            ? Path.Combine(webRoot, "app", "index.html")
            : Path.Combine(environment.ContentRootPath, "wwwroot", "app", "index.html");
    }

    private static AppShellAssets? ParseAssets(string html)
    {
        var headOpenIdx = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
        var headCloseIdx = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        var bodyCloseIdx = html.IndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        var rootCloseIdx = html.IndexOf("</kahla-root>", StringComparison.OrdinalIgnoreCase);

        if (headOpenIdx < 0 || headCloseIdx <= headOpenIdx || rootCloseIdx < 0 || bodyCloseIdx <= rootCloseIdx)
        {
            return null;
        }

        var headInner = html[headOpenIdx..headCloseIdx];
        string headAssets;
        var lastHeadScriptCloseIdx = headInner.LastIndexOf("</script>", StringComparison.OrdinalIgnoreCase);
        if (lastHeadScriptCloseIdx >= 0)
        {
            headAssets = headInner[(lastHeadScriptCloseIdx + "</script>".Length)..].Trim();
        }
        else
        {
            headAssets = ExtractFallbackHeadAssets(headInner);
        }

        var bodyAssets = html[(rootCloseIdx + "</kahla-root>".Length)..bodyCloseIdx].Trim();
        var scriptHashes = new List<string>();
        foreach (Match match in InlineScriptRegex().Matches(headAssets + "\n" + bodyAssets))
        {
            var body = match.Groups["body"].Value;
            if (!string.IsNullOrEmpty(body))
            {
                var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
                scriptHashes.Add($"'sha256-{hash}'");
            }
        }

        return new AppShellAssets(headAssets, bodyAssets, scriptHashes);
    }

    private static string ExtractFallbackHeadAssets(string headInner)
    {
        var parts = new List<string>();
        var idx = 0;
        while (idx < headInner.Length)
        {
            var nextStyle = headInner.IndexOf("<style", idx, StringComparison.OrdinalIgnoreCase);
            var nextLink = headInner.IndexOf("<link", idx, StringComparison.OrdinalIgnoreCase);
            var nextNoscript = headInner.IndexOf("<noscript", idx, StringComparison.OrdinalIgnoreCase);

            var start = -1;
            var tag = string.Empty;
            if (nextStyle >= 0)
            {
                start = nextStyle;
                tag = "style";
            }
            if (nextLink >= 0 && (start < 0 || nextLink < start))
            {
                start = nextLink;
                tag = "link";
            }
            if (nextNoscript >= 0 && (start < 0 || nextNoscript < start))
            {
                start = nextNoscript;
                tag = "noscript";
            }

            if (start < 0)
            {
                break;
            }

            if (tag == "link")
            {
                var end = headInner.IndexOf('>', start);
                if (end < 0)
                {
                    break;
                }
                var fragment = headInner[start..(end + 1)];
                if (fragment.Contains("rel=\"stylesheet\"", StringComparison.OrdinalIgnoreCase) ||
                    fragment.Contains("rel='stylesheet'", StringComparison.OrdinalIgnoreCase) ||
                    fragment.Contains("rel=stylesheet", StringComparison.OrdinalIgnoreCase))
                {
                    parts.Add(fragment);
                }
                idx = end + 1;
            }
            else
            {
                var closeTag = $"</{tag}>";
                var end = headInner.IndexOf(closeTag, start, StringComparison.OrdinalIgnoreCase);
                if (end < 0)
                {
                    break;
                }
                parts.Add(headInner[start..(end + closeTag.Length)]);
                idx = end + closeTag.Length;
            }
        }

        return string.Join(Environment.NewLine, parts);
    }
}

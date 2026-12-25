using System.Collections.Concurrent;
using Microsoft.Playwright;

namespace Aiursoft.Kahla.Tests.BrowserTests;

internal sealed class BrowserDiagnostics(IBrowserContext context, Func<Uri, bool> isTestOrigin)
{
    private readonly ConcurrentQueue<(bool Blocking, string Message)> _entries = new();

    public void Start()
    {
        context.Console += (_, message) =>
        {
            if (message.Type is not ("warning" or "error" or "assert")) return;
            var location = message.Location;
            // 只记录外部资源加载错误；非预期的应用控制台错误仍阻断测试。
            var externalResource = message.Text.StartsWith("Failed to load resource:", StringComparison.Ordinal) &&
                                   Uri.TryCreate(location, UriKind.Absolute, out var source) && !isTestOrigin(source);
            Record(message.Type != "warning" && !externalResource,
                $"Console {message.Type} at {DisplayLocation(location)}: {message.Text}");
        };
        context.WebError += (_, error) =>
            Record(true, $"Unhandled JavaScript error at {DisplayLocation(error.Page?.Url)}: {error.Error}");
        context.RequestFailed += (_, request) =>
        {
            var blocking = request.Failure != "net::ERR_ABORTED" && IsCritical(request) && isTestOrigin(new Uri(request.Url));
            Record(blocking, $"Request failed: {request.Method} {DisplayLocation(request.Url)} ({request.ResourceType}): {request.Failure}");
        };
        context.Response += (_, response) =>
        {
            if (response.Status < 400) return;
            var blocking = isTestOrigin(new Uri(response.Url)) && (response.Status >= 500 || IsCritical(response.Request));
            Record(blocking, $"HTTP {response.Status}: {response.Request.Method} {DisplayLocation(response.Url)} ({response.Request.ResourceType})");
        };
    }

    public bool Report(Action<string> write)
    {
        var entries = _entries.ToArray().Distinct().ToArray();
        foreach (var (blocking, message) in entries)
            write($"[Browser {(blocking ? "error" : "diagnostic")}] {message}");
        return entries.Any(entry => entry.Blocking);
    }

    public static void AssertNoErrors(bool hasErrors) =>
        Assert.IsFalse(hasErrors, "Unexpected browser errors were detected. See the browser diagnostics in the test output.");

    private void Record(bool blocking, string message) => _entries.Enqueue((blocking, message));

    private static bool IsCritical(IRequest request) => request.ResourceType is
        "document" or "script" or "stylesheet" or "font" or "xhr" or "fetch";

    // Keep query strings such as OIDC parameters and signed resource URLs out of the test log.
    private static string DisplayLocation(string? location) =>
        Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.GetLeftPart(UriPartial.Path)
            : "<unknown source>";
}

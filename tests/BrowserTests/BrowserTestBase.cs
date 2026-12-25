using Aiursoft.Kahla.InMemory;
using Aiursoft.Kahla.Tests.IntegrationTests;
using Aiursoft.WebTools.Abstractions.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;
using static Aiursoft.WebTools.Extends;

namespace Aiursoft.Kahla.Tests.BrowserTests;

[TestCategory("Browser")]
public abstract class BrowserTestBase : TestBase
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private BrowserDiagnostics? _diagnostics;
    private bool _tracing;

    public TestContext TestContext { get; set; } = null!;
    protected IPage Page { get; private set; } = null!;
    protected IBrowserContext Context => _context!;
    protected override string[] ServerArguments => ["AppSettings:AuthProvider=Local"];
    protected virtual IBrowserType BrowserType(IPlaywright playwright) => playwright.Chromium;
    protected virtual BrowserTypeLaunchOptions LaunchOptions => new()
    {
        Channel = "chrome",
        Headless = true,
        ExecutablePath = Environment.GetEnvironmentVariable("TEMPLATE_TEST_BROWSER_EXECUTABLE")
    };

    [TestInitialize]
    public override async Task CreateServer()
    {
        await base.CreateServer();
        _playwright = await Playwright.CreateAsync();
        _browser = await BrowserType(_playwright).LaunchAsync(LaunchOptions);
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = Http.BaseAddress!.AbsoluteUri
        });
        _diagnostics = new BrowserDiagnostics(_context, IsTestOrigin);
        _diagnostics.Start();
        await _context.Tracing.StartAsync(new TracingStartOptions { Screenshots = true, Snapshots = true });
        _tracing = true;
        Page = await _context.NewPageAsync();
    }

    protected override async Task<IHost> CreateHostAsync(string[] arguments, int port) =>
        await AppAsync<BrowserStartup>(["--applicationName", typeof(Startup).Assembly.GetName().Name!, ..arguments], port: port);

    private sealed class BrowserStartup : Startup, IWebStartup
    {
        void IWebStartup.ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
        {
            base.ConfigureServices(configuration, environment, services);
            // 每个宿主独立命名，避免继承其他测试遗留的 Logo、头像等数据库引用。
            var databaseName = $"browser-{Guid.NewGuid():N}";
            services.RemoveAll<DbContextOptions<InMemoryContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<InMemoryContext>>();
            services.AddDbContext<InMemoryContext>(options => options.UseInMemoryDatabase(databaseName));
        }
    }

    protected override Task PrepareServerAsync(IHost server) => server.CopyAvatarFileAsync();

    private bool IsTestOrigin(Uri target) => Http.BaseAddress != null && Http.BaseAddress.IsBaseOf(target);

    [TestCleanup]
    public override async Task CleanServer()
    {
        try
        {
            if (_context != null)
            {
                try
                {
                    await SaveDiagnosticsAsync(_context);
                }
                finally
                {
                    await _context.CloseAsync();
                }
            }
        }
        finally
        {
            try
            {
                if (_browser != null)
                {
                    await _browser.CloseAsync();
                }
            }
            finally
            {
                _playwright?.Dispose();
                await base.CleanServer();
            }
        }
    }

    private async Task SaveDiagnosticsAsync(IBrowserContext context)
    {
        var passed = TestContext.CurrentTestOutcome == UnitTestOutcome.Passed;
        var hasBrowserErrors = _diagnostics?.Report(message => TestContext.WriteLine(message)) ?? false;
        if (passed && !hasBrowserErrors)
        {
            if (_tracing) await context.Tracing.StopAsync();
            return;
        }

        var directory = Directory.CreateDirectory(Path.Combine(
            Environment.GetEnvironmentVariable("TEMPLATE_TEST_RESULTS_DIR") ?? TestContext.ResultsDirectory!,
            "browser", Guid.NewGuid().ToString("N"))).FullName;
        if (_tracing)
        {
            await CaptureAsync("trace.zip", path => context.Tracing.StopAsync(new() { Path = path }));
        }
        if (Page is { IsClosed: false })
        {
            await CaptureAsync("page.png", path => Page.ScreenshotAsync(new() { Path = path, Timeout = 5_000 }));
        }
        if (passed)
        {
            BrowserDiagnostics.AssertNoErrors(hasBrowserErrors);
        }

        async Task CaptureAsync(string name, Func<string, Task> capture)
        {
            var path = Path.Combine(directory, name);
            try
            {
                await capture(path);
                TestContext.AddResultFile(path);
            }
            catch (PlaywrightException exception)
            {
                TestContext.WriteLine($"Failed to save {name}: {exception.Message}");
            }
        }
    }
}

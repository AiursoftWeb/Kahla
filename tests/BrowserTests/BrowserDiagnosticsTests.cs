using Aiursoft.DbTools;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Tests.BrowserTests;

[TestClass]
public class BrowserDiagnosticsTests : BrowserTestBase
{
    [TestMethod]
    public async Task BrowserHostsDoNotShareAvatarOrLogoSettings()
    {
        using var otherHost = await CreateHostAsync(ServerArguments, 0);
        await otherHost.UpdateDbAsync<TemplateDbContext>();
        await otherHost.SeedAsync();
        const string missingFile = "missing-from-another-host.png";
        using (var scope = otherHost.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var admin = await db.Users.SingleAsync(user => user.Email == "admin@default.com");
            admin.AvatarRelativePath = missingFile;
            var logo = await db.GlobalSettings.SingleOrDefaultAsync(setting => setting.Key == SettingsMap.ProjectLogo);
            if (logo == null)
                db.GlobalSettings.Add(new GlobalSetting { Key = SettingsMap.ProjectLogo, Value = missingFile });
            else
                logo.Value = missingFile;
            await db.SaveChangesAsync();
        }

        using var ownScope = Server!.Services.CreateScope();
        var ownDb = ownScope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        Assert.AreEqual(User.DefaultAvatarPath,
            (await ownDb.Users.SingleAsync(user => user.Email == "admin@default.com")).AvatarRelativePath);
        Assert.IsFalse(await ownDb.GlobalSettings.AnyAsync(setting =>
            setting.Key == SettingsMap.ProjectLogo && setting.Value == missingFile),
            "Browser hosts must not inherit another host's file references.");
    }

    [TestMethod]
    public async Task CapturesWarningsAndRejectsUnexpectedErrorsAcrossPages()
    {
        await using var context = await Context.Browser!.NewContextAsync();
        // 单独的探针上下文避免将故意触发的错误计入本用例的清理断言。
        var diagnostics = new BrowserDiagnostics(context, Http.BaseAddress!.IsBaseOf);
        diagnostics.Start();
        await context.RouteAsync("**/browser-diagnostics/probe", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = "<script>console.warn('fixture warning')</script>"
        }));
        await context.RouteAsync("**/browser-diagnostics/failure?*", route => route.FulfillAsync(new() { Status = 500 }));
        await context.RouteAsync("**/browser-diagnostics/offline", route => route.AbortAsync("connectionfailed"));

        var page = await context.NewPageAsync();
        var probe = new Uri(Http.BaseAddress!, "/browser-diagnostics/probe").AbsoluteUri;
        await page.GotoAsync(probe);
        List<string> output = [];
        BrowserDiagnostics.AssertNoErrors(diagnostics.Report(output.Add));
        Assert.IsTrue(output.Any(line => line.Contains("Console warning", StringComparison.Ordinal) &&
                                         line.Contains("fixture warning", StringComparison.Ordinal)));

        var second = await context.NewPageAsync();
        await second.GotoAsync(probe);
        var unhandled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.WebError += (_, _) => unhandled.TrySetResult();
        await second.EvaluateAsync("() => { console.error('fixture console error'); setTimeout(() => { throw new Error('fixture exception'); }, 0); }");
        await unhandled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await second.EvaluateAsync("async () => { await fetch('./failure?token=fixture-secret'); await fetch('./offline').catch(() => {}); }");
        output.Clear();
        var hasErrors = diagnostics.Report(output.Add);
        Assert.ThrowsExactly<AssertFailedException>(() => BrowserDiagnostics.AssertNoErrors(hasErrors));
        Assert.IsTrue(output.Any(line => line.StartsWith("[Browser error]", StringComparison.Ordinal) && line.Contains("fixture console error", StringComparison.Ordinal)));
        Assert.IsTrue(output.Any(line => line.StartsWith("[Browser error] Unhandled JavaScript error", StringComparison.Ordinal) && line.Contains("fixture exception", StringComparison.Ordinal)));
        Assert.IsTrue(output.Any(line => line.StartsWith("[Browser error] HTTP 500", StringComparison.Ordinal) && line.Contains("/browser-diagnostics/failure", StringComparison.Ordinal)));
        Assert.IsTrue(output.Any(line => line.StartsWith("[Browser error] Request failed", StringComparison.Ordinal) && line.Contains("/browser-diagnostics/offline", StringComparison.Ordinal)));
        Assert.IsFalse(output.Any(line => line.Contains("fixture-secret", StringComparison.Ordinal)));
    }
}

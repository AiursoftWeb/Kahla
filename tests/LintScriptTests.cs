using System.Diagnostics;

namespace Aiursoft.Kahla.Tests;

[TestClass]
public class LintScriptTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lint.sh")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing lint.sh.");
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunLintInSandboxAsync(
        string jbScriptBody,
        string? preExistingReport = null,
        Dictionary<string, string>? extraFiles = null)
    {
        var repoRoot = FindRepoRoot();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"template-lint-test-{Guid.NewGuid():N}");
        var binDir = Path.Combine(tempRoot, "bin");
        var srcDir = Path.Combine(tempRoot, "src");
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(srcDir);

        try
        {
            File.Copy(Path.Combine(repoRoot, "lint.sh"), Path.Combine(tempRoot, "lint.sh"));
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "Sample.sln"), string.Empty);
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "nuget.config"), "<configuration />");
            await File.WriteAllTextAsync(Path.Combine(srcDir, "Safe.cs"), "public class Safe { }");

            if (extraFiles is not null)
            {
                foreach (var (relativePath, content) in extraFiles)
                {
                    var fullPath = Path.Combine(tempRoot, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                    await File.WriteAllTextAsync(fullPath, content);
                }
            }

            if (preExistingReport is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(tempRoot, "analyze_output.xml"), preExistingReport);
            }

            var dotnetStubPath = Path.Combine(binDir, "dotnet");
            await File.WriteAllTextAsync(dotnetStubPath, "#!/bin/bash\nexit 0\n");

            var jbStubPath = Path.Combine(binDir, "jb");
            await File.WriteAllTextAsync(jbStubPath, $"#!/bin/bash\n{jbScriptBody}\n");

            if (!OperatingSystem.IsWindows())
            {
                var execMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                File.SetUnixFileMode(dotnetStubPath, execMode);
                File.SetUnixFileMode(jbStubPath, execMode);
            }

            var psi = new ProcessStartInfo("bash", "lint.sh")
            {
                WorkingDirectory = tempRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.Environment["PATH"] = $"{binDir}:{Environment.GetEnvironmentVariable("PATH")}";
            psi.Environment["CI"] = "true";

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start bash process.");
            var stdOutTask = process.StandardOutput.ReadToEndAsync();
            var stdErrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            return (process.ExitCode, await stdOutTask, await stdErrTask);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task LintFailsWhenInspectCodeFailsWithoutGeneratingReport()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync("exit 1");

        Assert.AreNotEqual(0, result.ExitCode);
        StringAssert.Contains(result.StdErr, "failed to generate analyze_output.xml");
        Assert.IsFalse(result.StdOut.Contains("Linting PASSED!", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LintFailsWhenInspectCodeSucceedsWithoutWritingReport()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync("exit 0");

        Assert.AreNotEqual(0, result.ExitCode);
        StringAssert.Contains(result.StdErr, "failed to generate analyze_output.xml");
        Assert.IsFalse(result.StdOut.Contains("Linting PASSED!", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LintFailsAndIgnoresStaleReportWhenInspectCodeFails()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        const string staleCleanReport = """
            <?xml version="1.0" encoding="utf-8"?>
            <Report ToolsVersion="2024.3">
              <IssueTypes />
              <Issues />
            </Report>
            """;

        var result = await RunLintInSandboxAsync("exit 1", preExistingReport: staleCleanReport);

        Assert.AreNotEqual(0, result.ExitCode);
        StringAssert.Contains(result.StdErr, "failed to generate analyze_output.xml");
        Assert.IsFalse(result.StdOut.Contains("Linting PASSED!", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LintFailsWhenGeneratedReportIsTruncatedOrInvalidXml()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync("""
            echo "not valid report content" > analyze_output.xml
            exit 0
            """);

        Assert.AreNotEqual(0, result.ExitCode);
        StringAssert.Contains(result.StdErr, "invalid or incomplete");
        Assert.IsFalse(result.StdOut.Contains("Linting PASSED!", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LintPassesWhenValidCleanReportIsGenerated()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync("""
            cat <<'EOF' > analyze_output.xml
            <?xml version="1.0" encoding="utf-8"?>
            <Report ToolsVersion="2024.3">
              <IssueTypes>
                <IssueType Id="InconsistentNaming" Severity="WARNING" />
              </IssueTypes>
              <Issues />
            </Report>
            EOF
            exit 0
            """);

        Assert.AreEqual(0, result.ExitCode, result.StdErr);
        StringAssert.Contains(result.StdOut, "Linting PASSED!");
    }

    [TestMethod]
    public async Task LintFailsWhenValidReportContainsWarning()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync("""
            cat <<'EOF' > analyze_output.xml
            <?xml version="1.0" encoding="utf-8"?>
            <Report ToolsVersion="2024.3">
              <IssueTypes>
                <IssueType Id="UnusedVariable" Severity="WARNING" />
              </IssueTypes>
              <Issues>
                <Project Name="Sample">
                  <Issue TypeId="UnusedVariable" File="src\Safe.cs" Line="1" Message="Local variable is unused" />
                </Project>
              </Issues>
            </Report>
            EOF
            exit 0
            """);

        Assert.AreEqual(1, result.ExitCode);
        StringAssert.Contains(result.StdOut, "Linting FAILED!");
        StringAssert.Contains(result.StdOut, "src/Safe.cs");
        StringAssert.Contains(result.StdOut, "Local variable is unused");
    }

    [TestMethod]
    public async Task LintFailsWhenOidcSaveTokensIsEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync(
            "exit 0",
            extraFiles: new Dictionary<string, string>
            {
                ["src/Auth.cs"] = "options.SaveTokens = true;"
            });

        Assert.AreEqual(1, result.ExitCode);
        StringAssert.Contains(result.StdOut, "OIDC SaveTokens must remain disabled");
    }

    [TestMethod]
    public async Task LintFailsWhenSqliteSharedCacheIsConfigured()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync(
            "exit 0",
            extraFiles: new Dictionary<string, string>
            {
                ["src/appsettings.json"] = """{ "ConnectionStrings": { "Default": "DataSource=app.db;Cache=Shared" } }"""
            });

        Assert.AreEqual(1, result.ExitCode);
        StringAssert.Contains(result.StdOut, "SQLite Cache=Shared is forbidden");
    }

    [TestMethod]
    public async Task LintFailsWhenMoqDependencyIsReferenced()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Shell script test runs on Unix environments.");
        }

        var result = await RunLintInSandboxAsync(
            "exit 0",
            extraFiles: new Dictionary<string, string>
            {
                ["tests/Sample.Tests.csproj"] = """<Project><ItemGroup><PackageReference Include="Moq" Version="4.20.0" /></ItemGroup></Project>"""
            });

        Assert.AreEqual(1, result.ExitCode);
        StringAssert.Contains(result.StdOut, "Moq is forbidden");
    }
}

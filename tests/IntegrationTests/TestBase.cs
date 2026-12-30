using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.DbTools;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using static Aiursoft.WebTools.Extends;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

public abstract class TestBase
{
    protected readonly HttpClient Http;
    protected IHost? Server;
    private string? _storagePath;

    protected TestBase()
    {
        var cookieContainer = new CookieContainer();
        var handler = new HttpClientHandler
        {
            CookieContainer = cookieContainer,
            AllowAutoRedirect = false
        };
        Http = new HttpClient(handler);
    }

    protected virtual string[] ServerArguments => [];

    protected virtual Task PrepareServerAsync(IHost server) => Task.CompletedTask;

    protected virtual async Task<IHost> CreateHostAsync(string[] arguments, int port) =>
        await AppAsync<Startup>(arguments, port: port);

    [TestInitialize]
    public virtual async Task CreateServer()
    {
        using var reservation = new TestPortReservation();
        Http.BaseAddress = new Uri($"http://localhost:{reservation.Port}");
        _storagePath = Directory.CreateTempSubdirectory("AiursoftTests-").FullName;
        try
        {
            Server = await CreateHostAsync([..ServerArguments, $"Storage:Path={_storagePath}"], reservation.Port);
            reservation.ConfigureServer(Server);
            await PrepareServerAsync(Server);
            await Server.UpdateDbAsync<TemplateDbContext>();
            await Server.SeedAsync();
            await Server.StartAsync();
        }
        catch
        {
            Server?.Dispose();
            Server = null;
            Directory.Delete(_storagePath, recursive: true);
            throw;
        }
    }

    [TestCleanup]
    public virtual async Task CleanServer()
    {
        try
        {
            if (Server != null)
            {
                await Server.StopAsync();
            }
        }
        finally
        {
            Server?.Dispose();
            Server = null;
            if (_storagePath != null && Directory.Exists(_storagePath))
            {
                Directory.Delete(_storagePath, recursive: true);
            }
        }
    }

    protected async Task<string> GetAntiCsrfToken(string url)
    {
        var candidates = new[] { url, "/", "/Manage/ChangeProfile", "/Account/Login" };
        foreach (var candidate in candidates)
        {
            var response = await Http.GetAsync(candidate);
            if (!response.IsSuccessStatusCode)
            {
                continue;
            }

            var html = await response.Content.ReadAsStringAsync();
            var match = Regex.Match(html,
                @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }

        throw new InvalidOperationException($"Could not find anti-CSRF token on page: {url}");
    }

    protected async Task<HttpResponseMessage> PostForm(string url, Dictionary<string, string> data, string? tokenUrl = null, bool includeToken = true)
    {
        if (includeToken && !data.ContainsKey("__RequestVerificationToken"))
        {
            var token = await GetAntiCsrfToken(tokenUrl ?? url);
            data["__RequestVerificationToken"] = token;
        }
        return await Http.PostAsync(url, new FormUrlEncodedContent(data));
    }

    protected void AssertRedirect(HttpResponseMessage response, string expectedLocation, bool exact = true)
    {
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        var actualLocation = response.Headers.Location?.OriginalString ?? string.Empty;
        var baseUri = Http.BaseAddress?.ToString() ?? "____";
        
        if (actualLocation.StartsWith(baseUri))
        {
            actualLocation = actualLocation.Substring(baseUri.Length - 1); // Keep the leading slash
        }

        if (exact)
        {
            Assert.AreEqual(expectedLocation, actualLocation, $"Expected redirect to {expectedLocation}, but was {actualLocation}");
        }
        else
        {
            Assert.StartsWith(expectedLocation, actualLocation);
        }
    }

    protected async Task AcceptCurrentLegalTermsAsync(HttpClient client)
    {
        var acceptResponse = await client.PostAsJsonAsync("/api/session/accept-legal-terms", new AcceptLegalTermsRequest
        {
            Version = User.CurrentLegalTermsVersion,
            ConfirmedAge18AndTerms = true
        });
        acceptResponse.EnsureSuccessStatusCode();
    }

    protected async Task LoginAsAdmin(bool acceptLegalTerms = true)
    {
        var loginResponse = await PostForm("/Account/Login", new Dictionary<string, string>
        {
            { "EmailOrUserName", "admin@default.com" },
            { "Password", "Admin@123456!" }
        });
        Assert.AreEqual(HttpStatusCode.Found, loginResponse.StatusCode);
        if (acceptLegalTerms)
        {
            await AcceptCurrentLegalTermsAsync(Http);
        }
    }

    protected async Task<(string email, string password)> RegisterAndLoginAsync(bool acceptLegalTerms = true)
    {
        var email = $"test-{Guid.NewGuid()}@aiursoft.com";
        var password = "Test-Password-123";

        var registerResponse = await PostForm("/Account/Register", new Dictionary<string, string>
        {
            { "Email", email },
            { "Password", password },
            { "ConfirmPassword", password }
        });
        Assert.AreEqual(HttpStatusCode.Found, registerResponse.StatusCode);

        if (acceptLegalTerms)
        {
            await AcceptCurrentLegalTermsAsync(Http);
        }

        return (email, password);
    }

    protected T GetService<T>() where T : notnull
    {
        if (Server == null) throw new InvalidOperationException("Server is not started.");
        return Server.Services.GetRequiredService<T>();
    }
}

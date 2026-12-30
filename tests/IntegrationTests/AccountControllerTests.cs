using System.Net;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class AccountControllerTests : TestBase
{
    [TestMethod]
    public async Task GetLogin()
    {
        var url = "/Account/Login";
        var response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    [TestMethod]
    public async Task GetRegister()
    {
        var url = "/Account/Register";
        var response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    [TestMethod]
    public async Task RegisterFailure()
    {
        // Invalid model (empty email)
        var response = await PostForm("/Account/Register", new Dictionary<string, string>
        {
            { "Email", "" },
            { "Password", "Password123!" },
            { "ConfirmPassword", "Password123!" }
        });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task RegisterDuplicateUserName()
    {
        // First registration
        var email1 = $"user-{Guid.NewGuid()}@a.com";
        var firstResponse = await PostForm("/Account/Register", new Dictionary<string, string>
        {
            { "Email", email1 },
            { "Password", "Password123!" },
            { "ConfirmPassword", "Password123!" }
        });
        AssertRedirect(firstResponse, "/app");
        await PostForm("/Account/LogOff", new Dictionary<string, string>());

        // Second registration with same prefix but different domain must succeed (no username-prefix collision DoS)
        var email2 = email1.Split('@')[0] + "@b.com";
        var otherDomainResponse = await PostForm("/Account/Register", new Dictionary<string, string>
        {
            { "Email", email2 },
            { "Password", "Password123!" },
            { "ConfirmPassword", "Password123!" }
        });
        AssertRedirect(otherDomainResponse, "/app");
        await PostForm("/Account/LogOff", new Dictionary<string, string>());

        // Re-registering the exact same email must fail cleanly
        var duplicateEmailResponse = await PostForm("/Account/Register", new Dictionary<string, string>
        {
            { "Email", email1 },
            { "Password", "Password123!" },
            { "ConfirmPassword", "Password123!" }
        });
        Assert.AreEqual(HttpStatusCode.OK, duplicateEmailResponse.StatusCode);
        var html = await duplicateEmailResponse.Content.ReadAsStringAsync();
        Assert.Contains("This email address is already registered.", html);
    }
}

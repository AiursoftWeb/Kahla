using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.Configuration;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaGovernanceTests : TestBase
{
    private sealed class UserSession(HttpClient client, string userId) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public string UserId { get; } = userId;

        public void Dispose() => Client.Dispose();
    }

    private sealed class FilesUploadResult
    {
        public string Path { get; init; } = string.Empty;
    }

    private async Task<UserSession> CreateUserSessionAsync(string prefix)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler) { BaseAddress = Http.BaseAddress };

        var tokenPage = await client.GetAsync("/Account/Register");
        tokenPage.EnsureSuccessStatusCode();
        var html = await tokenPage.Content.ReadAsStringAsync();
        var tokenMatch = Regex.Match(html, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(tokenMatch.Success, "Missing CSRF token on /Account/Register");

        var userName = $"{prefix}-{Guid.NewGuid():N}"[..20];
        var email = $"{userName}@aiursoft.com";
        const string password = "Test-Password-123";

        var register = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password,
            ["ConfirmPassword"] = password,
            ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, register.StatusCode);
        await AcceptCurrentLegalTermsAsync(client);

        var meResp = await client.GetAsync("/api/session/me");
        meResp.EnsureSuccessStatusCode();
        var meJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await meResp.Content.ReadAsStringAsync())!;
        var userId = meJson["id"]!.ToString()!;
        return new UserSession(client, userId);
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response) where T : AiurResponse
    {
        var raw = await response.Content.ReadAsStringAsync();
        var parsed = JsonConvert.DeserializeObject<T>(raw);
        Assert.IsNotNull(parsed, $"Failed to deserialize AiurProtocol response ({response.StatusCode}): {raw}");
        return parsed;
    }

    private static async Task<string> ExtractAntiForgeryTokenAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(match.Success, $"Missing anti-forgery token on {url}");
        return match.Groups[1].Value;
    }

    private static byte[] CreateValidPngBytes()
    {
        using var bitmap = new SKBitmap(24, 24);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Teal);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    [TestMethod]
    public async Task RegularUserIsForbiddenFromGovernanceEndpoints()
    {
        using var regular = await CreateUserSessionAsync("govreg");

        Assert.AreEqual(HttpStatusCode.Redirect, (await regular.Client.GetAsync("/Reports/Index")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Redirect, (await regular.Client.GetAsync("/Threads/Index")).StatusCode);

        var registerToken = await ExtractAntiForgeryTokenAsync(regular.Client, "/Manage/ChangePassword");
        var reportPost = await regular.Client.PostAsync("/Reports/UpdateStatus", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = "1",
            ["status"] = nameof(ReportStatus.Resolved),
            ["__RequestVerificationToken"] = registerToken
        }));
        Assert.AreEqual(HttpStatusCode.Redirect, reportPost.StatusCode);
        Assert.Contains("/Error/Code403", reportPost.Headers.Location?.ToString() ?? string.Empty);

        var dissolvePost = await regular.Client.PostAsync("/Threads/Dissolve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = "1",
            ["__RequestVerificationToken"] = registerToken
        }));
        Assert.AreEqual(HttpStatusCode.Redirect, dissolvePost.StatusCode);
        Assert.Contains("/Error/Code403", dissolvePost.Headers.Location?.ToString() ?? string.Empty);
    }

    [TestMethod]
    public async Task AdminCanModerateReportsWorkflow()
    {
        using var reporter = await CreateUserSessionAsync("govrep");
        using var target = await CreateUserSessionAsync("govtgt");

        var createReport = await ReadProtocolAsync<AiurValue<int>>(
            await reporter.Client.PostAsJsonAsync("/api/reports", new CreateReportRequest
            {
                TargetUserId = target.UserId,
                Reason = "Spamming suspicious external links."
            }));
        Assert.AreEqual(Code.JobDone, createReport.Code);
        var reportId = createReport.Value;

        await LoginAsAdmin();

        var pendingResp = await Http.GetAsync("/Reports/Index?filter=pending");
        pendingResp.EnsureSuccessStatusCode();
        var pendingHtml = await pendingResp.Content.ReadAsStringAsync();
        Assert.Contains("Spamming suspicious external links.", pendingHtml);

        var resolveResp = await PostForm("/Reports/UpdateStatus", new Dictionary<string, string>
        {
            ["id"] = reportId.ToString(),
            ["status"] = nameof(ReportStatus.Resolved),
            ["filter"] = "pending"
        });
        AssertRedirect(resolveResp, "/Reports?filter=pending");

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var saved = await db.Reports.AsNoTracking().SingleAsync(r => r.Id == reportId);
            Assert.AreEqual(ReportStatus.Resolved, saved.Status);
        }

        // Reopen and then dismiss
        await PostForm("/Reports/UpdateStatus", new Dictionary<string, string>
        {
            ["id"] = reportId.ToString(),
            ["status"] = nameof(ReportStatus.Pending),
            ["filter"] = "resolved"
        });
        await PostForm("/Reports/UpdateStatus", new Dictionary<string, string>
        {
            ["id"] = reportId.ToString(),
            ["status"] = nameof(ReportStatus.Dismissed),
            ["filter"] = "pending"
        });

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var saved = await db.Reports.AsNoTracking().SingleAsync(r => r.Id == reportId);
            Assert.AreEqual(ReportStatus.Dismissed, saved.Status);
        }
    }

    [TestMethod]
    public async Task AdminCanInspectUpdateAndDissolveThreadMetadataOnly()
    {
        using var owner = await CreateUserSessionAsync("govown");
        const string secretBody = "TOP_SECRET_MESSAGE_BODY_XYZ";

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await owner.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Governance Secret Room",
                AllowSearchByName = true,
                AllowDirectJoinWithoutInvitation = false,
                AllowMemberSoftInvitation = true,
                AllowMembersSendMessages = true,
                AllowMembersEnlistAllMembers = true
            }));
        Assert.AreEqual(Code.ResultShown, group.Code);

        var sent = await ReadProtocolAsync<SendMessageResponse>(
            await owner.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput
                    {
                        Content = secretBody,
                        Preview = secretBody
                    }
                ]
            }));
        Assert.AreEqual(Code.JobDone, sent.Code);

        // Upload a private Vault image into the thread so dissolve must remove it too
        var grant = await ReadProtocolAsync<StorageUploadTokenResponse>(
            await owner.Client.PostAsync($"/api/storage/threads/{group.Id}/upload-token?kind=image", null));
        string uploadedPath;
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(CreateValidPngBytes()), "file", "evidence.png");
            var uploadResp = await owner.Client.PostAsync(grant.UploadUrl, form);
            uploadResp.EnsureSuccessStatusCode();
            var result = JsonConvert.DeserializeObject<FilesUploadResult>(await uploadResp.Content.ReadAsStringAsync())!;
            uploadedPath = result.Path;
        }

        string vaultPhysicalPath;
        using (var scope = Server!.Services.CreateScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StorageService>();
            vaultPhysicalPath = storage.GetFilePhysicalPath(uploadedPath, isVault: true);
            Assert.IsTrue(File.Exists(vaultPhysicalPath), "Expected uploaded Vault file to exist before dissolve.");
        }

        await LoginAsAdmin();

        // /Threads/Index and /Threads/Details show metadata only — never message bodies or previews
        var indexHtml = await (await Http.GetAsync($"/Threads/Index?query={group.Id}")).Content.ReadAsStringAsync();
        Assert.Contains("Governance Secret Room", indexHtml);
        Assert.DoesNotContain(secretBody, indexHtml);

        var detailsHtml = await (await Http.GetAsync($"/Threads/Details/{group.Id}")).Content.ReadAsStringAsync();
        Assert.Contains("Governance Secret Room", detailsHtml);
        Assert.Contains(">1<", detailsHtml);
        Assert.DoesNotContain(secretBody, detailsHtml);

        // Admin updates thread policies
        var policyResp = await PostForm("/Threads/UpdatePolicies", new Dictionary<string, string>
        {
            ["id"] = group.Id.ToString(),
            ["allowDirectJoinWithoutInvitation"] = "true",
            ["allowSearchByName"] = "false",
            ["allowMemberSoftInvitation"] = "false",
            ["allowMembersSendMessages"] = "false",
            ["allowMembersEnlistAllMembers"] = "false"
        });
        AssertRedirect(policyResp, $"/Threads/Details/{group.Id}");

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var updated = await db.ChatThreads.AsNoTracking().SingleAsync(t => t.Id == group.Id);
            Assert.IsTrue(updated.AllowDirectJoinWithoutInvitation);
            Assert.IsFalse(updated.AllowSearchByName);
            Assert.IsFalse(updated.AllowMemberSoftInvitation);
            Assert.IsFalse(updated.AllowMembersSendMessages);
            Assert.IsFalse(updated.AllowMembersEnlistAllMembers);
        }

        // Admin dissolves thread: DB row, ArrayDb partition, and Vault directory are all removed
        var dissolveResp = await PostForm("/Threads/Dissolve", new Dictionary<string, string>
        {
            ["id"] = group.Id.ToString()
        });
        AssertRedirect(dissolveResp, "/Threads");

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var messageStorage = scope.ServiceProvider.GetRequiredService<MessageStorageService>();
            Assert.IsFalse(await db.ChatThreads.AnyAsync(t => t.Id == group.Id));
            Assert.AreEqual(0, messageStorage.GetCount(group.Id));
        }

        Assert.IsFalse(File.Exists(vaultPhysicalPath), "Expected Vault attachment to be deleted on dissolve.");
    }

    [TestMethod]
    public async Task GlobalSettingsControlGroupCreationAndAttachmentSizeLimit()
    {
        using var regular = await CreateUserSessionAsync("govset");
        await LoginAsAdmin();

        // Restrict group creation and cap chat attachments to 12 MB
        await PostForm("/GlobalSettings/Edit", new Dictionary<string, string>
        {
            ["Key"] = SettingsMap.AllowUserCreateGroup,
            ["Value"] = "False"
        });
        await PostForm("/GlobalSettings/Edit", new Dictionary<string, string>
        {
            ["Key"] = SettingsMap.MaxChatAttachmentSizeMb,
            ["Value"] = "12"
        });

        try
        {
            var regularAttempt = await ReadProtocolAsync<AiurResponse>(
                await regular.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Blocked Regular Group"
                }));
            Assert.AreEqual(Code.Unauthorized, regularAttempt.Code);

            var adminAttempt = await ReadProtocolAsync<ThreadDetailResponse>(
                await Http.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Admin Allowed Group"
                }));
            Assert.AreEqual(Code.ResultShown, adminAttempt.Code);

            var fileToken = await ReadProtocolAsync<StorageUploadTokenResponse>(
                await Http.PostAsync($"/api/storage/threads/{adminAttempt.Id}/upload-token?kind=file", null));
            Assert.AreEqual(Code.ResultShown, fileToken.Code);
            Assert.AreEqual(12, fileToken.MaxSizeInMb);
        }
        finally
        {
            // Restore defaults so other tests in the host are unaffected
            await PostForm("/GlobalSettings/Edit", new Dictionary<string, string>
            {
                ["Key"] = SettingsMap.AllowUserCreateGroup,
                ["Value"] = "True"
            });
            await PostForm("/GlobalSettings/Edit", new Dictionary<string, string>
            {
                ["Key"] = SettingsMap.MaxChatAttachmentSizeMb,
                ["Value"] = "100"
            });
        }
    }

    [TestMethod]
    public async Task ErpIndexAndThreadDetailsSupportPagination()
    {
        await LoginAsAdmin();

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await Http.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "ERP Paginated Group" }));
        Assert.AreEqual(Code.ResultShown, group.Code);

        // Seed 55 extra users, reports, and group memberships so page 2 is non-empty on all 3 views.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var admin = await db.Users.FirstAsync(u => u.UserName == "admin");
            var now = DateTime.UtcNow;

            var newUsers = new List<User>(55);
            for (var i = 0; i < 55; i++)
            {
                var uname = $"pg{i:D2}-{Guid.NewGuid():N}"[..16];
                newUsers.Add(new User
                {
                    UserName = uname,
                    NormalizedUserName = uname.ToUpperInvariant(),
                    Email = $"{uname}@aiursoft.com",
                    NormalizedEmail = $"{uname}@aiursoft.com".ToUpperInvariant(),
                    DisplayName = $"PageUser-{i:D2}",
                    CreationTime = now.AddDays(1).AddSeconds(-i)
                });
            }

            db.Users.AddRange(newUsers);
            await db.SaveChangesAsync();

            var relations = newUsers.Select((u, idx) => new UserThreadRelation
            {
                UserId = u.Id,
                ThreadId = group.Id,
                JoinTime = now.AddSeconds(idx + 1)
            }).ToList();
            db.UserThreadRelations.AddRange(relations);

            var reports = newUsers.Select((u, idx) => new Report
            {
                TriggerId = admin.Id,
                TargetId = u.Id,
                TargetThreadId = group.Id,
                Reason = $"Pagination report #{idx:D2}",
                Status = ReportStatus.Pending,
                ReportTime = now.AddDays(1).AddSeconds(-idx)
            }).ToList();
            db.Reports.AddRange(reports);
            await db.SaveChangesAsync();
        }

        var usersPage1 = await Http.GetStringAsync("/Users/Index?page=1");
        var usersPage2 = await Http.GetStringAsync("/Users/Index?page=2");
        Assert.Contains("PageUser-00", usersPage1);
        Assert.DoesNotContain("PageUser-54", usersPage1);
        Assert.Contains("PageUser-54", usersPage2);

        var reportsPage1 = await Http.GetStringAsync("/Reports/Index?filter=pending&page=1");
        var reportsPage2 = await Http.GetStringAsync("/Reports/Index?filter=pending&page=2");
        Assert.Contains("Pagination report #00", reportsPage1);
        Assert.DoesNotContain("Pagination report #54", reportsPage1);
        Assert.Contains("Pagination report #54", reportsPage2);

        var detailsPage1 = await Http.GetStringAsync($"/Threads/Details/{group.Id}?page=1");
        var detailsPage2 = await Http.GetStringAsync($"/Threads/Details/{group.Id}?page=2");
        Assert.Contains(">56<", detailsPage1);
        Assert.Contains("PageUser-00", detailsPage1);
        Assert.DoesNotContain("PageUser-54", detailsPage1);
        Assert.Contains("PageUser-54", detailsPage2);
    }
}

using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaDomainApiTests : TestBase
{
    private sealed class UserSession(HttpClient client, string userId, string userName) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public string UserId { get; } = userId;
        public string UserName { get; } = userName;

        public void Dispose() => Client.Dispose();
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

        var meResp = await client.GetAsync("/api/session/me");
        meResp.EnsureSuccessStatusCode();
        var meJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await meResp.Content.ReadAsStringAsync())!;
        var userId = meJson["id"]!.ToString()!;
        return new UserSession(client, userId, userName);
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response) where T : AiurResponse
    {
        var raw = await response.Content.ReadAsStringAsync();
        var parsed = JsonConvert.DeserializeObject<T>(raw);
        Assert.IsNotNull(parsed, $"Failed to deserialize AiurProtocol response ({response.StatusCode}): {raw}");
        return parsed;
    }

    [TestMethod]
    public async Task ContactsBlocksSearchAndPreferencesWorkflow()
    {
        using var alice = await CreateUserSessionAsync("alice");
        using var bob = await CreateUserSessionAsync("bob");

        // Search finds Bob by username
        var search1 = await ReadProtocolAsync<SearchResponse>(
            await alice.Client.GetAsync($"/api/search?query={bob.UserName}"));
        Assert.AreEqual(Code.ResultShown, search1.Code);
        Assert.IsTrue(search1.Users.Any(u => u.Id == bob.UserId));

        // Add Bob as contact (and check idempotent re-add)
        var add1 = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/contacts/{bob.UserId}", null));
        Assert.AreEqual(Code.JobDone, add1.Code);
        var add2 = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/contacts/{bob.UserId}", null));
        Assert.AreEqual(Code.NoActionTaken, add2.Code);

        var contacts = await ReadProtocolAsync<AiurCollection<ContactView>>(await alice.Client.GetAsync("/api/contacts"));
        Assert.AreEqual(Code.ResultShown, contacts.Code);
        Assert.IsNotNull(contacts.Items);
        Assert.HasCount(1, contacts.Items);
        Assert.AreEqual(bob.UserId, contacts.Items.First().User.Id);

        // Bob disables search by name & sets bio
        var prefUpdate = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
            {
                Bio = "Offline-first fan",
                AllowSearchByName = false,
                ThemeId = 2
            }));
        Assert.AreEqual(Code.JobDone, prefUpdate.Code);

        var bobPrefs = await ReadProtocolAsync<UserPreferencesView>(await bob.Client.GetAsync("/api/session/preferences"));
        Assert.AreEqual("Offline-first fan", bobPrefs.Bio);
        Assert.IsFalse(bobPrefs.AllowSearchByName);
        Assert.AreEqual(2, bobPrefs.ThemeId);

        var searchHidden = await ReadProtocolAsync<SearchResponse>(
            await alice.Client.GetAsync($"/api/search?query={bob.UserName}"));
        Assert.IsFalse(searchHidden.Users.Any(u => u.Id == bob.UserId));

        // Alice blocks Bob -> automatically removes contact and prevents DM in either direction
        var block = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/blocks/{bob.UserId}", null));
        Assert.AreEqual(Code.JobDone, block.Code);

        var contactsAfterBlock = await ReadProtocolAsync<AiurCollection<ContactView>>(await alice.Client.GetAsync("/api/contacts"));
        Assert.IsNotNull(contactsAfterBlock.Items);
        Assert.IsEmpty(contactsAfterBlock.Items);

        var blocksList = await ReadProtocolAsync<AiurCollection<BlockView>>(await alice.Client.GetAsync("/api/blocks"));
        Assert.IsNotNull(blocksList.Items);
        Assert.HasCount(1, blocksList.Items);
        Assert.AreEqual(bob.UserId, blocksList.Items.First().User.Id);

        var dmWhileBlocked = await ReadProtocolAsync<AiurResponse>(await bob.Client.PostAsync($"/api/threads/direct/{alice.UserId}", null));
        Assert.AreEqual(Code.Unauthorized, dmWhileBlocked.Code);

        // Unblock restores ability to interact
        var unblock = await ReadProtocolAsync<AiurResponse>(await alice.Client.DeleteAsync($"/api/blocks/{bob.UserId}"));
        Assert.AreEqual(Code.JobDone, unblock.Code);
    }

    [TestMethod]
    public async Task DirectMessageIdempotencyAndHardInvitationPrivacy()
    {
        using var alice = await CreateUserSessionAsync("dmalice");
        using var bob = await CreateUserSessionAsync("dmbob");
        using var charlie = await CreateUserSessionAsync("dmchar");

        // DM creation is idempotent across both users
        var dm1 = await ReadProtocolAsync<ThreadDetailResponse>(await alice.Client.PostAsync($"/api/threads/direct/{bob.UserId}", null));
        Assert.AreEqual(Code.ResultShown, dm1.Code);
        Assert.IsTrue(dm1.IsDirectMessage);
        Assert.AreEqual(bob.UserId, dm1.PeerUser?.Id);

        var dm2 = await ReadProtocolAsync<ThreadDetailResponse>(await bob.Client.PostAsync($"/api/threads/direct/{alice.UserId}", null));
        Assert.AreEqual(dm1.Id, dm2.Id);
        Assert.AreEqual(alice.UserId, dm2.PeerUser?.Id);

        // Charlie disables hard invitations -> Alice is blocked until Charlie adds Alice as contact
        await charlie.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
        {
            AllowHardInvitation = false
        });
        var blockedDm = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/threads/direct/{charlie.UserId}", null));
        Assert.AreEqual(Code.Unauthorized, blockedDm.Code);

        var charlieAddsAlice = await ReadProtocolAsync<AiurResponse>(await charlie.Client.PostAsync($"/api/contacts/{alice.UserId}", null));
        Assert.AreEqual(Code.JobDone, charlieAddsAlice.Code);

        var allowedDm = await ReadProtocolAsync<ThreadDetailResponse>(await alice.Client.PostAsync($"/api/threads/direct/{charlie.UserId}", null));
        Assert.AreEqual(Code.ResultShown, allowedDm.Code);
        Assert.IsGreaterThan(0, allowedDm.Id);
    }

    [TestMethod]
    public async Task GroupThreadPermissionsRolesOwnershipAndPublicJoin()
    {
        using var alice = await CreateUserSessionAsync("grpalice");
        using var bob = await CreateUserSessionAsync("grpbob");
        using var charlie = await CreateUserSessionAsync("grpchar");

        // Create private-join group with member listing hidden for non-admins
        var created = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Kahla Core Team",
                AllowDirectJoinWithoutInvitation = false,
                AllowSearchByName = true,
                AllowMemberSoftInvitation = false,
                AllowMembersSendMessages = true,
                AllowMembersEnlistAllMembers = false
            }));
        Assert.AreEqual(Code.ResultShown, created.Code);
        Assert.AreEqual(alice.UserId, created.OwnerUserId);
        Assert.AreEqual(UserThreadRole.Admin, created.MyRole);

        // Bob cannot join or view before being invited
        var deniedJoin = await ReadProtocolAsync<AiurResponse>(await bob.Client.PostAsync($"/api/threads/{created.Id}/join", null));
        Assert.AreEqual(Code.Unauthorized, deniedJoin.Code);
        var deniedDetails = await ReadProtocolAsync<AiurResponse>(await bob.Client.GetAsync($"/api/threads/{created.Id}"));
        Assert.AreEqual(Code.Unauthorized, deniedDetails.Code);

        // Alice invites Bob and Charlie
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/threads/{created.Id}/invite/{bob.UserId}", null))).Code);
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/threads/{created.Id}/invite/{charlie.UserId}", null))).Code);

        // Non-admin Bob only sees Owner + himself when AllowMembersEnlistAllMembers == false
        var bobVisibleMembers = await ReadProtocolAsync<AiurCollection<ThreadMemberView>>(await bob.Client.GetAsync($"/api/threads/{created.Id}/members"));
        Assert.IsNotNull(bobVisibleMembers.Items);
        Assert.HasCount(2, bobVisibleMembers.Items);
        Assert.IsFalse(bobVisibleMembers.Items.Any(m => m.User.Id == charlie.UserId));

        // Regular member Bob cannot update settings, kick Charlie, promote, or dissolve
        var bobEditDenied = await ReadProtocolAsync<AiurResponse>(await bob.Client.PutAsJsonAsync($"/api/threads/{created.Id}", new UpdateThreadRequest { Name = "Hacked" }));
        Assert.AreEqual(Code.Unauthorized, bobEditDenied.Code);
        var bobKickDenied = await ReadProtocolAsync<AiurResponse>(await bob.Client.DeleteAsync($"/api/threads/{created.Id}/members/{charlie.UserId}"));
        Assert.AreEqual(Code.Unauthorized, bobKickDenied.Code);
        var bobDissolveDenied = await ReadProtocolAsync<AiurResponse>(await bob.Client.DeleteAsync($"/api/threads/{created.Id}"));
        Assert.AreEqual(Code.Unauthorized, bobDissolveDenied.Code);

        // Owner Alice promotes Bob to Admin -> Bob can edit name and kick regular Member Charlie, but cannot kick Owner Alice
        var promote = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{created.Id}/members/{bob.UserId}/role", new PromoteMemberRequest { Role = UserThreadRole.Admin }));
        Assert.AreEqual(Code.JobDone, promote.Code);

        var bobEditOk = await ReadProtocolAsync<ThreadDetailResponse>(
            await bob.Client.PutAsJsonAsync($"/api/threads/{created.Id}", new UpdateThreadRequest { Name = "Kahla Core V2", AllowDirectJoinWithoutInvitation = true }));
        Assert.AreEqual(Code.ResultShown, bobEditOk.Code);
        Assert.AreEqual("Kahla Core V2", bobEditOk.Name);

        var bobKickOwnerDenied = await ReadProtocolAsync<AiurResponse>(await bob.Client.DeleteAsync($"/api/threads/{created.Id}/members/{alice.UserId}"));
        Assert.AreEqual(Code.Unauthorized, bobKickOwnerDenied.Code);
        var bobKickCharlieOk = await ReadProtocolAsync<AiurResponse>(await bob.Client.DeleteAsync($"/api/threads/{created.Id}/members/{charlie.UserId}"));
        Assert.AreEqual(Code.JobDone, bobKickCharlieOk.Code);

        // Now AllowDirectJoinWithoutInvitation == true -> Charlie can search and direct-join
        var searchGroups = await ReadProtocolAsync<SearchResponse>(await charlie.Client.GetAsync("/api/search?query=Core%20V2"));
        Assert.IsTrue(searchGroups.Threads.Any(t => t.Id == created.Id && t.AllowDirectJoinWithoutInvitation));
        var charlieRejoin = await ReadProtocolAsync<AiurResponse>(await charlie.Client.PostAsync($"/api/threads/{created.Id}/join", null));
        Assert.AreEqual(Code.JobDone, charlieRejoin.Code);

        // Update personal muted/pinned/read index state
        var stateUpdate = await ReadProtocolAsync<AiurResponse>(
            await charlie.Client.PutAsJsonAsync($"/api/threads/{created.Id}/me", new UpdateMyThreadStateRequest
            {
                Muted = true,
                Pinned = true,
                ReadMessageIndex = 42
            }));
        Assert.AreEqual(Code.JobDone, stateUpdate.Code);
        var charlieThreads = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(await charlie.Client.GetAsync("/api/threads"));
        Assert.IsNotNull(charlieThreads.Items);
        var charlieEntry = charlieThreads.Items.Single(t => t.Id == created.Id);
        Assert.IsTrue(charlieEntry.Muted);
        Assert.IsTrue(charlieEntry.Pinned);
        Assert.AreEqual(42, charlieEntry.ReadMessageIndex);

        // Owner cannot leave while others remain -> must transfer ownership first, then leave, then new owner dissolves
        var ownerLeaveConflict = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/threads/{created.Id}/leave", null));
        Assert.AreEqual(Code.Conflict, ownerLeaveConflict.Code);

        var transfer = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/threads/{created.Id}/transfer-owner/{bob.UserId}", null));
        Assert.AreEqual(Code.JobDone, transfer.Code);

        var aliceLeave = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsync($"/api/threads/{created.Id}/leave", null));
        Assert.AreEqual(Code.JobDone, aliceLeave.Code);

        var bobDissolve = await ReadProtocolAsync<AiurResponse>(await bob.Client.DeleteAsync($"/api/threads/{created.Id}"));
        Assert.AreEqual(Code.JobDone, bobDissolve.Code);

        var gone = await ReadProtocolAsync<AiurResponse>(await charlie.Client.GetAsync($"/api/threads/{created.Id}"));
        Assert.AreEqual(Code.NotFound, gone.Code);
    }

    [TestMethod]
    public async Task DevicesVapidAutoGenerationAndReportsWorkflow()
    {
        using var alice = await CreateUserSessionAsync("devalice");
        using var bob = await CreateUserSessionAsync("devbob");

        // Zero-config VAPID public key is auto-generated as uncompressed P-256 EC point (65 bytes starting with 0x04)
        var vapid = await ReadProtocolAsync<VapidPublicKeyResponse>(await alice.Client.GetAsync("/api/devices/vapid-public-key"));
        Assert.AreEqual(Code.ResultShown, vapid.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(vapid.PublicKey));
        var base64 = vapid.PublicKey.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        var rawPublicBytes = Convert.FromBase64String(base64);
        Assert.HasCount(65, rawPublicBytes);
        Assert.AreEqual(0x04, rawPublicBytes[0]);

        // Device register, deduplicated update, cross-user delete protection, self delete
        var reg1 = await ReadProtocolAsync<AiurValue<long>>(await alice.Client.PostAsJsonAsync("/api/devices", new RegisterDeviceRequest
        {
            Name = "Chrome on Linux",
            PushEndpoint = "https://push.example.com/sub/123",
            PushP256Dh = "p256dh-sample-key",
            PushAuth = "auth-sample-secret"
        }));
        Assert.AreEqual(Code.JobDone, reg1.Code);

        var reg2 = await ReadProtocolAsync<AiurValue<long>>(await alice.Client.PostAsJsonAsync("/api/devices", new RegisterDeviceRequest
        {
            Name = "Chrome on Linux (Updated)",
            PushEndpoint = "https://push.example.com/sub/123",
            PushP256Dh = "p256dh-sample-key-2",
            PushAuth = "auth-sample-secret-2"
        }));
        Assert.AreEqual(reg1.Value, reg2.Value);

        var bobDeleteDenied = await ReadProtocolAsync<AiurResponse>(await bob.Client.DeleteAsync($"/api/devices/{reg1.Value}"));
        Assert.AreEqual(Code.NotFound, bobDeleteDenied.Code);

        var aliceDevices = await ReadProtocolAsync<AiurCollection<DeviceView>>(await alice.Client.GetAsync("/api/devices"));
        Assert.IsNotNull(aliceDevices.Items);
        Assert.HasCount(1, aliceDevices.Items);
        Assert.AreEqual("Chrome on Linux (Updated)", aliceDevices.Items.First().Name);

        var aliceDeleteOk = await ReadProtocolAsync<AiurResponse>(await alice.Client.DeleteAsync($"/api/devices/{reg1.Value}"));
        Assert.AreEqual(Code.JobDone, aliceDeleteOk.Code);

        // Reports: reject self-report, accept valid report
        var selfReport = await ReadProtocolAsync<AiurResponse>(await alice.Client.PostAsJsonAsync("/api/reports", new CreateReportRequest
        {
            TargetUserId = alice.UserId,
            Reason = "Self report should fail"
        }));
        Assert.AreEqual(Code.InvalidInput, selfReport.Code);

        var reportOk = await ReadProtocolAsync<AiurValue<int>>(await alice.Client.PostAsJsonAsync("/api/reports", new CreateReportRequest
        {
            TargetUserId = bob.UserId,
            Reason = "Spam messages in public group"
        }));
        Assert.AreEqual(Code.JobDone, reportOk.Code);

        var myReports = await ReadProtocolAsync<AiurCollection<ReportView>>(await alice.Client.GetAsync("/api/reports/mine"));
        Assert.IsNotNull(myReports.Items);
        Assert.HasCount(1, myReports.Items);
        Assert.AreEqual(ReportStatus.Pending, myReports.Items.First().Status);
        Assert.AreEqual(bob.UserId, myReports.Items.First().TargetUserId);
    }
}

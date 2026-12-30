using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.SDK;
using Aiursoft.Kahla.SDK.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services;
using Newtonsoft.Json;
using SkiaSharp;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaDomainApiTests : TestBase
{
    private sealed class UserSession(HttpClient client, CookieContainer cookies, string userId, string userName) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public CookieContainer Cookies { get; } = cookies;
        public string UserId { get; } = userId;
        public string UserName { get; } = userName;

        public void Dispose() => Client.Dispose();
    }

    private async Task<UserSession> CreateUserSessionAsync(string prefix)
    {
        var cookies = new CookieContainer();
        var handler = new HttpClientHandler
        {
            CookieContainer = cookies,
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
        return new UserSession(client, cookies, userId, userName);
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response) where T : AiurResponse
    {
        var raw = await response.Content.ReadAsStringAsync();
        var parsed = JsonConvert.DeserializeObject<T>(raw);
        Assert.IsNotNull(parsed, $"Failed to deserialize AiurProtocol response ({response.StatusCode}): {raw}");
        return parsed;
    }

    private static async Task SoftInviteAndJoinAsync(UserSession inviter, UserSession invitee, int threadId)
    {
        var issued = await ReadProtocolAsync<CreateSoftInviteResponse>(
            await inviter.Client.PostAsJsonAsync($"/api/threads/{threadId}/soft-invite", new CreateSoftInviteRequest
            {
                InvitedUserId = invitee.UserId
            }));
        Assert.AreEqual(Code.JobDone, issued.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(issued.Token));

        var accepted = await ReadProtocolAsync<ThreadDetailResponse>(
            await invitee.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = issued.Token
            }));
        Assert.AreEqual(Code.ResultShown, accepted.Code);
        Assert.AreEqual(threadId, accepted.Id);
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
    public async Task ContactsExposeLiveOnlineStatusAndUserProfileReturnsRelationAndCommonGroups()
    {
        using var alice = await CreateUserSessionAsync("prof_a");
        using var bob = await CreateUserSessionAsync("prof_b");

        // 404 on unknown user
        var missing = await ReadProtocolAsync<AiurResponse>(await alice.Client.GetAsync("/api/users/does-not-exist-user"));
        Assert.AreEqual(Code.NotFound, missing.Code);

        // Set bio on Bob and add Bob as contact
        await bob.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
        {
            Bio = "Realtime IM architect",
            EnableHideMyOnlineStatus = false
        });
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PostAsync($"/api/contacts/{bob.UserId}", null))).Code);

        // Initially offline -> ContactsApiController reports IsOnline == false
        var contactsOffline = await ReadProtocolAsync<AiurCollection<ContactView>>(await alice.Client.GetAsync("/api/contacts"));
        Assert.IsNotNull(contactsOffline.Items);
        Assert.AreEqual(false, contactsOffline.Items.Single(c => c.User.Id == bob.UserId).User.IsOnline);

        // Connect Bob over a real WebSocket -> Contacts, Search, and Profile report IsOnline == true
        using var bobWs = new System.Net.WebSockets.ClientWebSocket();
        var cookieHeader = bob.Cookies.GetCookieHeader(Http.BaseAddress!);
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            bobWs.Options.SetRequestHeader("Cookie", cookieHeader);
        }

        using var wsCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bobWs.ConnectAsync(new Uri($"ws://localhost:{Http.BaseAddress!.Port}/api/ws"), wsCts.Token);
        try
        {
            var pingBytes = System.Text.Encoding.UTF8.GetBytes("{\"type\":\"ping\"}");
            await bobWs.SendAsync(pingBytes, System.Net.WebSockets.WebSocketMessageType.Text, true, wsCts.Token);
            var pongBuffer = new byte[1024];
            var pongResult = await bobWs.ReceiveAsync(pongBuffer, wsCts.Token);
            Assert.AreEqual(System.Net.WebSockets.WebSocketMessageType.Text, pongResult.MessageType);
            StringAssert.Contains(System.Text.Encoding.UTF8.GetString(pongBuffer, 0, pongResult.Count), "pong");

            var contactsOnline = await ReadProtocolAsync<AiurCollection<ContactView>>(await alice.Client.GetAsync("/api/contacts"));
            Assert.IsNotNull(contactsOnline.Items);
            Assert.AreEqual(true, contactsOnline.Items.Single(c => c.User.Id == bob.UserId).User.IsOnline);

            var searchOnline = await ReadProtocolAsync<SearchResponse>(await alice.Client.GetAsync($"/api/search?query={bob.UserName}"));
            Assert.AreEqual(true, searchOnline.Users.Single(u => u.Id == bob.UserId).IsOnline);

            // Create DM and a shared group with Bob
            var dm = await ReadProtocolAsync<ThreadDetailResponse>(await alice.Client.PostAsync($"/api/threads/direct/{bob.UserId}", null));
            var group = await ReadProtocolAsync<ThreadDetailResponse>(
                await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Common Engineers" }));
            await SoftInviteAndJoinAsync(alice, bob, group.Id);

            var profile = await ReadProtocolAsync<UserProfileResponse>(await alice.Client.GetAsync($"/api/users/{bob.UserId}"));
            Assert.AreEqual(Code.ResultShown, profile.Code);
            Assert.AreEqual(bob.UserId, profile.User.Id);
            Assert.AreEqual("Realtime IM architect", profile.User.Bio);
            Assert.AreEqual(true, profile.User.IsOnline);
            Assert.IsTrue(profile.IsKnownContact);
            Assert.IsFalse(profile.IsBlockedByMe);
            Assert.IsFalse(profile.HasBlockedMe);
            Assert.AreEqual(dm.Id, profile.DirectThreadId);
            Assert.HasCount(1, profile.CommonGroups);
            Assert.AreEqual(group.Id, profile.CommonGroups[0].Id);
            Assert.AreEqual("Common Engineers", profile.CommonGroups[0].Name);
            Assert.AreEqual(2, profile.CommonGroups[0].MemberCount);

            // Blocking hides presence and clears IsKnownContact
            Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
                await alice.Client.PostAsync($"/api/blocks/{bob.UserId}", null))).Code);
            var blockedProfile = await ReadProtocolAsync<UserProfileResponse>(await alice.Client.GetAsync($"/api/users/{bob.UserId}"));
            Assert.IsTrue(blockedProfile.IsBlockedByMe);
            Assert.IsFalse(blockedProfile.IsKnownContact);
            Assert.IsNull(blockedProfile.User.IsOnline);
        }
        finally
        {
            if (bobWs.State == System.Net.WebSockets.WebSocketState.Open)
            {
                await bobWs.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            }
        }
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

        // Alice issues stateless soft invites; Bob and Charlie explicitly accept to join
        await SoftInviteAndJoinAsync(alice, bob, created.Id);
        await SoftInviteAndJoinAsync(alice, charlie, created.Id);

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

        // Kicked Charlie cannot directly rejoin even when AllowDirectJoinWithoutInvitation == true
        var searchGroups = await ReadProtocolAsync<SearchResponse>(await charlie.Client.GetAsync("/api/search?query=Core%20V2"));
        Assert.IsTrue(searchGroups.Threads.Any(t => t.Id == created.Id && t.AllowDirectJoinWithoutInvitation));
        var charlieBlockedRejoin = await ReadProtocolAsync<AiurResponse>(await charlie.Client.PostAsync($"/api/threads/{created.Id}/join", null));
        Assert.AreEqual(Code.Unauthorized, charlieBlockedRejoin.Code);

        // Admin Bob explicitly re-invites Charlie -> lifts kick ban and allows Charlie back in
        var reinvite = await ReadProtocolAsync<CreateSoftInviteResponse>(
            await bob.Client.PostAsJsonAsync($"/api/threads/{created.Id}/soft-invite", new CreateSoftInviteRequest { InvitedUserId = charlie.UserId }));
        Assert.AreEqual(Code.JobDone, reinvite.Code);
        var charlieRejoin = await ReadProtocolAsync<ThreadDetailResponse>(
            await charlie.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest { Token = reinvite.Token }));
        Assert.AreEqual(Code.ResultShown, charlieRejoin.Code);

        // Send 2 messages so ReadMessageIndex clamping preserves valid progress up to totalCount
        var seedMsgs = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{created.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput { Content = "First" },
                    new PushMessageCommitInput { Content = "Second" }
                ]
            }));
        Assert.AreEqual(Code.JobDone, seedMsgs.Code);

        // Update personal muted/pinned/read index state (oversized index clamps to totalCount = 2)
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
        Assert.AreEqual(2, charlieEntry.ReadMessageIndex);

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

    [TestMethod]
    public async Task StatelessSoftInviteSecurityLifecycleAndRevocation()
    {
        using var alice = await CreateUserSessionAsync("sialice");
        using var bob = await CreateUserSessionAsync("sibob");
        using var charlie = await CreateUserSessionAsync("sichar");
        using var dave = await CreateUserSessionAsync("sidave");

        // Bob turns OFF AllowHardInvitation: strangers cannot hard-invite (DM) him,
        // but soft-invite tokens for groups STILL work because Bob must explicitly accept.
        await bob.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
        {
            AllowHardInvitation = false
        });
        var blockedHardInvite = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PostAsync($"/api/threads/direct/{bob.UserId}", null));
        Assert.AreEqual(Code.Unauthorized, blockedHardInvite.Code);

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Zero-Spam Guild",
                AllowMemberSoftInvitation = false
            }));
        Assert.AreEqual(Code.ResultShown, group.Code);

        // Alice issues soft invite for Bob -> Bob is NOT forcibly added yet!
        var bobInvite = await ReadProtocolAsync<CreateSoftInviteResponse>(
            await alice.Client.PostAsJsonAsync($"/api/threads/{group.Id}/soft-invite", new CreateSoftInviteRequest
            {
                InvitedUserId = bob.UserId
            }));
        Assert.AreEqual(Code.JobDone, bobInvite.Code);
        Assert.AreEqual(group.Id, bobInvite.ThreadId);
        Assert.AreEqual("Zero-Spam Guild", bobInvite.ThreadName);
        Assert.AreEqual(bob.UserId, bobInvite.InvitedUserId);
        Assert.AreEqual(1, bobInvite.MemberCount);
        Assert.IsFalse(string.IsNullOrWhiteSpace(bobInvite.InviterDisplayName));
        Assert.IsFalse(bobInvite.CanSendDirectMessage);

        var aliceThreads = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
            await alice.Client.GetAsync("/api/threads"));
        Assert.IsNotNull(aliceThreads.Items);
        var groupSummary = aliceThreads.Items.Single(t => t.Id == group.Id);
        Assert.IsFalse(groupSummary.AllowMemberSoftInvitation);

        var bobNotMemberYet = await ReadProtocolAsync<AiurResponse>(await bob.Client.GetAsync($"/api/threads/{group.Id}"));
        Assert.AreEqual(Code.Unauthorized, bobNotMemberYet.Code);

        // Forwarding protection: Charlie cannot inspect or complete Bob's token
        var charlieInspect = await ReadProtocolAsync<AiurResponse>(
            await charlie.Client.PostAsJsonAsync("/api/threads/soft-invite/inspect", new SoftInviteTokenRequest
            {
                Token = bobInvite.Token
            }));
        Assert.AreEqual(Code.Unauthorized, charlieInspect.Code);
        var charlieSteal = await ReadProtocolAsync<AiurResponse>(
            await charlie.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = bobInvite.Token
            }));
        Assert.AreEqual(Code.Unauthorized, charlieSteal.Code);

        // Tampering & expiration protection
        var tamperedToken = bobInvite.Token[..^2] + (bobInvite.Token.EndsWith("aa", StringComparison.Ordinal) ? "bb" : "aa");
        var tamperedResp = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = tamperedToken
            }));
        Assert.AreEqual(Code.Unauthorized, tamperedResp.Code);

        var tokenService = GetService<SoftInviteTokenService>();
        var (expiredToken, _) = tokenService.CreateToken(group.Id, alice.UserId, bob.UserId, TimeSpan.FromMilliseconds(-1));
        var expiredResp = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = expiredToken
            }));
        Assert.AreEqual(Code.Unauthorized, expiredResp.Code);

        // Bob inspects and accepts his valid token -> becomes Member; duplicate complete returns Conflict
        var bobPreview = await ReadProtocolAsync<SoftInvitePreviewResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/soft-invite/inspect", new SoftInviteTokenRequest
            {
                Token = bobInvite.Token
            }));
        Assert.AreEqual(Code.ResultShown, bobPreview.Code);
        Assert.AreEqual("Zero-Spam Guild", bobPreview.ThreadName);
        Assert.AreEqual(alice.UserId, bobPreview.Inviter.Id);
        Assert.IsFalse(bobPreview.AlreadyJoined);

        var bobJoined = await ReadProtocolAsync<ThreadDetailResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = bobInvite.Token
            }));
        Assert.AreEqual(Code.ResultShown, bobJoined.Code);
        Assert.AreEqual(UserThreadRole.Member, bobJoined.MyRole);

        var bobDoubleJoin = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = bobInvite.Token
            }));
        Assert.AreEqual(Code.Conflict, bobDoubleJoin.Code);

        // Regular member Bob cannot issue soft invites when AllowMemberSoftInvitation == false
        var bobDeniedInvite = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/threads/{group.Id}/soft-invite", new CreateSoftInviteRequest
            {
                InvitedUserId = dave.UserId
            }));
        Assert.AreEqual(Code.Unauthorized, bobDeniedInvite.Code);

        // Owner enables AllowMemberSoftInvitation -> Bob issues token for Dave -> Owner disables it again -> token instantly revoked!
        Assert.AreEqual(Code.ResultShown, (await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
            {
                AllowMemberSoftInvitation = true
            }))).Code);

        var daveInvite = await ReadProtocolAsync<CreateSoftInviteResponse>(
            await bob.Client.PostAsJsonAsync($"/api/threads/{group.Id}/soft-invite", new CreateSoftInviteRequest
            {
                InvitedUserId = dave.UserId
            }));
        Assert.AreEqual(Code.JobDone, daveInvite.Code);

        Assert.AreEqual(Code.ResultShown, (await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
            {
                AllowMemberSoftInvitation = false
            }))).Code);

        var daveRevoked = await ReadProtocolAsync<AiurResponse>(
            await dave.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = daveInvite.Token
            }));
        Assert.AreEqual(Code.Unauthorized, daveRevoked.Code);
    }

    [TestMethod]
    public async Task GroupDefaultAvatarReturnsMemberCollageRespectingPrivacyAndCustomIcon()
    {
        static byte[] MakePng(SKColor color)
        {
            using var bitmap = new SKBitmap(16, 16);
            bitmap.Erase(color);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        static async Task<string> UploadAvatarAsync(UserSession session, string fileName, SKColor color)
        {
            var grant = await ReadProtocolAsync<StorageUploadTokenResponse>(
                await session.Client.PostAsync("/api/storage/avatar/upload-token", null));
            Assert.AreEqual(Code.ResultShown, grant.Code);

            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(MakePng(color)), "file", fileName);
            var uploadResp = await session.Client.PostAsync(grant.UploadUrl, form);
            uploadResp.EnsureSuccessStatusCode();
            var uploaded = JsonConvert.DeserializeObject<Dictionary<string, object?>>(
                await uploadResp.Content.ReadAsStringAsync())!;
            var path = (uploaded.GetValueOrDefault("Path") ?? uploaded.GetValueOrDefault("path"))!.ToString()!;

            var prefResp = await ReadProtocolAsync<AiurResponse>(
                await session.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
                {
                    AvatarRelativePath = path
                }));
            Assert.AreEqual(Code.JobDone, prefResp.Code);
            return path;
        }

        var sessions = new List<UserSession>();
        try
        {
            var owner = await CreateUserSessionAsync("gowner");
            sessions.Add(owner);
            var ownerAvatar = await UploadAvatarAsync(owner, "owner.png", SKColors.RoyalBlue);

            // 1-member group returns owner's avatar
            var group = await ReadProtocolAsync<ThreadDetailResponse>(
                await owner.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
                {
                    Name = "Nine Grid Test Group",
                    AllowDirectJoinWithoutInvitation = true,
                    AllowSearchByName = true,
                    AllowMemberSoftInvitation = true,
                    AllowMembersSendMessages = true,
                    AllowMembersEnlistAllMembers = true
                }));
            Assert.AreEqual(Code.ResultShown, group.Code);
            Assert.IsFalse(group.HasCustomIcon);
            Assert.HasCount(1, group.MemberAvatarUrls);
            StringAssert.Contains(group.MemberAvatarUrls[0], ownerAvatar);
            StringAssert.EndsWith(group.MemberAvatarUrls[0], "?w=64&square=true");

            // 2-member group returns the OTHER member's avatar for each viewer
            var m1 = await CreateUserSessionAsync("gm1");
            sessions.Add(m1);
            var m1Avatar = await UploadAvatarAsync(m1, "m1.png", SKColors.DeepPink);
            Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
                await m1.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);

            var ownerTwo = await ReadProtocolAsync<ThreadDetailResponse>(
                await owner.Client.GetAsync($"/api/threads/{group.Id}"));
            var m1Two = await ReadProtocolAsync<ThreadDetailResponse>(
                await m1.Client.GetAsync($"/api/threads/{group.Id}"));
            Assert.HasCount(1, ownerTwo.MemberAvatarUrls);
            StringAssert.Contains(ownerTwo.MemberAvatarUrls[0], m1Avatar);
            Assert.HasCount(1, m1Two.MemberAvatarUrls);
            StringAssert.Contains(m1Two.MemberAvatarUrls[0], ownerAvatar);

            // Add 2 more members -> 4 avatars in GET /api/threads
            for (var i = 2; i <= 3; i++)
            {
                var member = await CreateUserSessionAsync($"gm{i}");
                sessions.Add(member);
                await UploadAvatarAsync(member, $"m{i}.png", SKColors.SeaGreen);
                Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
                    await member.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);
            }

            var listFour = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
                await owner.Client.GetAsync("/api/threads"));
            var summaryFour = listFour.Items!.Single(t => t.Id == group.Id);
            Assert.IsFalse(summaryFour.HasCustomIcon);
            Assert.HasCount(4, summaryFour.MemberAvatarUrls);
            Assert.IsTrue(summaryFour.MemberAvatarUrls.All(u => u.EndsWith("?w=64&square=true", StringComparison.Ordinal)));

            // Add 6 more members -> total 10 members, capped at 9 avatar URLs
            for (var i = 4; i <= 9; i++)
            {
                var member = await CreateUserSessionAsync($"gm{i}");
                sessions.Add(member);
                Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
                    await member.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);
            }

            var listTen = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
                await owner.Client.GetAsync("/api/threads"));
            Assert.HasCount(9, listTen.Items!.Single(t => t.Id == group.Id).MemberAvatarUrls);

            // Privacy rule: disabling AllowMembersEnlistAllMembers hides collage from non-admin members
            var hidden = await ReadProtocolAsync<ThreadDetailResponse>(
                await owner.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
                {
                    AllowMembersEnlistAllMembers = false
                }));
            Assert.AreEqual(Code.ResultShown, hidden.Code);
            Assert.HasCount(9, hidden.MemberAvatarUrls);

            var m1HiddenList = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
                await m1.Client.GetAsync("/api/threads"));
            Assert.IsEmpty(m1HiddenList.Items!.Single(t => t.Id == group.Id).MemberAvatarUrls);
            var m1HiddenDetail = await ReadProtocolAsync<ThreadDetailResponse>(
                await m1.Client.GetAsync($"/api/threads/{group.Id}"));
            Assert.IsEmpty(m1HiddenDetail.MemberAvatarUrls);

            // Custom icon overrides collage; resetting to default icon restores collage
            var iconGrant = await ReadProtocolAsync<StorageUploadTokenResponse>(
                await owner.Client.PostAsync($"/api/storage/threads/{group.Id}/icon-upload-token", null));
            string customIconPath;
            using (var iconForm = new MultipartFormDataContent())
            {
                iconForm.Add(new ByteArrayContent(MakePng(SKColors.Orange)), "file", "custom-group.png");
                var iconResp = await owner.Client.PostAsync(iconGrant.UploadUrl, iconForm);
                iconResp.EnsureSuccessStatusCode();
                var iconJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(
                    await iconResp.Content.ReadAsStringAsync())!;
                customIconPath = (iconJson.GetValueOrDefault("Path") ?? iconJson.GetValueOrDefault("path"))!.ToString()!;
            }

            var withCustom = await ReadProtocolAsync<ThreadDetailResponse>(
                await owner.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
                {
                    AllowMembersEnlistAllMembers = true,
                    IconFilePath = customIconPath
                }));
            Assert.IsTrue(withCustom.HasCustomIcon);
            Assert.IsEmpty(withCustom.MemberAvatarUrls);

            var resetDefault = await ReadProtocolAsync<ThreadDetailResponse>(
                await owner.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
                {
                    IconFilePath = KahlaConsts.DefaultAvatarPath
                }));
            Assert.IsFalse(resetDefault.HasCustomIcon);
            Assert.HasCount(9, resetDefault.MemberAvatarUrls);
        }
        finally
        {
            foreach (var s in sessions)
            {
                s.Dispose();
            }
        }
    }
}

using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.ArrayDb.Partitions;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.FileStorage;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaMessagesAndWebSocketTests : TestBase
{
    private sealed class UserSession(HttpClient client, CookieContainer cookies, string userId) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public CookieContainer Cookies { get; } = cookies;
        public string UserId { get; } = userId;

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
        return new UserSession(client, cookies, userId);
    }

    private async Task<ClientWebSocket> ConnectWebSocketAsync(UserSession user)
    {
        var ws = new ClientWebSocket();
        var cookieHeader = user.Cookies.GetCookieHeader(Http.BaseAddress!);
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            ws.Options.SetRequestHeader("Cookie", cookieHeader);
        }

        var wsUri = new Uri($"ws://localhost:{Http.BaseAddress!.Port}/api/ws");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await ws.ConnectAsync(wsUri, cts.Token);
        return ws;
    }

    private static async Task SendWsFrameAsync(ClientWebSocket ws, WsClientFrame frame)
    {
        var json = JsonConvert.SerializeObject(frame, KahlaRealtimeHub.WireJsonSettings);
        var bytes = Encoding.UTF8.GetBytes(json);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
    }

    private static async Task<WsServerFrame> ReceiveWsFrameAsync(ClientWebSocket ws, int timeoutMs = 5000)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs));
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new InvalidOperationException("WebSocket closed before receiving expected frame.");
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                break;
            }
        }

        var json = Encoding.UTF8.GetString(ms.ToArray());
        var frame = JsonConvert.DeserializeObject<WsServerFrame>(json, KahlaRealtimeHub.WireJsonSettings);
        Assert.IsNotNull(frame, $"Failed to deserialize WS frame: {json}");
        return frame;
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

        var accepted = await ReadProtocolAsync<ThreadDetailResponse>(
            await invitee.Client.PostAsJsonAsync("/api/threads/soft-invite/complete", new SoftInviteTokenRequest
            {
                Token = issued.Token
            }));
        Assert.AreEqual(Code.ResultShown, accepted.Code);
    }

    [TestMethod]
    public void Utf8RunePreviewEncodingNeverCorruptsMultiByteCharacters()
    {
        // 40 Chinese chars = 120 UTF-8 bytes -> must truncate cleanly at 33 chars (99 bytes), zero U+FFFD
        var chinese = new string('中', 40);
        var chineseBytes = MessageInDatabaseEntity.EncodePreview(chinese);
        Assert.HasCount(MessageInDatabaseEntity.PreviewMaxBytes, chineseBytes);
        var decodedChinese = MessageInDatabaseEntity.DecodeZeroPaddedUtf8(chineseBytes);
        Assert.AreEqual(33, decodedChinese.Length);
        Assert.IsFalse(decodedChinese.Contains('\uFFFD'));

        // Mixed ASCII + 4-byte emoji crossing the 100-byte boundary
        var emojiText = new string('a', 98) + "🚀🎉";
        var emojiBytes = MessageInDatabaseEntity.EncodePreview(emojiText);
        var decodedEmoji = MessageInDatabaseEntity.DecodeZeroPaddedUtf8(emojiBytes);
        Assert.AreEqual(new string('a', 98), decodedEmoji);
        Assert.IsFalse(decodedEmoji.Contains('\uFFFD'));

        // Multiline whitespace & embedded NUL bytes normalized safely
        var messy = "  Hello\r\n\tworld\0\n\nKahla!  ";
        var messyDecoded = MessageInDatabaseEntity.DecodeZeroPaddedUtf8(MessageInDatabaseEntity.EncodePreview(messy));
        Assert.AreEqual("Hello world Kahla!", messyDecoded);
    }

    [TestMethod]
    public async Task RestMessagesAuthorizationPaginationValidationAndThreadSummary()
    {
        using var alice = await CreateUserSessionAsync("msgalice");
        using var bob = await CreateUserSessionAsync("msgbob");
        using var charlie = await CreateUserSessionAsync("msgchar");

        var storage = GetService<MessageStorageService>();

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Announcements",
                AllowMembersSendMessages = false
            }));
        Assert.AreEqual(Code.ResultShown, group.Code);
        await SoftInviteAndJoinAsync(alice, bob, group.Id);

        // Reading empty thread must NOT allocate empty ArrayDb partition files on disk
        var emptyMessages = await ReadProtocolAsync<ThreadMessagesResponse>(
            await alice.Client.GetAsync($"/api/messages/{group.Id}?start=0&take=50"));
        Assert.AreEqual(Code.ResultShown, emptyMessages.Code);
        Assert.AreEqual(0, emptyMessages.TotalCount);
        Assert.IsEmpty(emptyMessages.Messages);
        var structurePath = Path.Combine(storage.StorageDirectory, $"{MessageStorageService.DatabaseName}_{group.Id}_structure.dat");
        Assert.IsFalse(File.Exists(structurePath), "Reading an empty thread must not create empty ArrayDb files.");

        // Non-member Charlie is rejected on read and write
        var charlieRead = await ReadProtocolAsync<AiurResponse>(await charlie.Client.GetAsync($"/api/messages/{group.Id}"));
        Assert.AreEqual(Code.Unauthorized, charlieRead.Code);
        var charlieSend = await ReadProtocolAsync<AiurResponse>(
            await charlie.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Intruder" }]
            }));
        Assert.AreEqual(Code.Unauthorized, charlieSend.Code);

        // Regular member Bob cannot send when AllowMembersSendMessages == false
        var bobMuted = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Can I talk?" }]
            }));
        Assert.AreEqual(Code.Unauthorized, bobMuted.Code);

        // Invalid client commit GUID is rejected
        var invalidGuid = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Id = "not-a-valid-guid", Content = "Bad ID" }]
            }));
        Assert.AreEqual(Code.InvalidInput, invalidGuid.Code);

        // Owner Alice sends 3 messages in one batch
        var customGuid = Guid.NewGuid().ToString("D");
        var aliceSend = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput { Id = customGuid, Content = "First message", Flags = 7, Ats = [bob.UserId] },
                    new PushMessageCommitInput { Content = "第二条中文消息 🚀" },
                    new PushMessageCommitInput { Content = "Third message" }
                ]
            }));
        Assert.AreEqual(Code.JobDone, aliceSend.Code);
        Assert.AreEqual(0, aliceSend.StartOffset);
        Assert.AreEqual(3, aliceSend.TotalCount);
        Assert.HasCount(3, aliceSend.Messages);
        Assert.AreEqual(customGuid, aliceSend.Messages[0].Id);
        Assert.AreEqual(0, aliceSend.Messages[0].Offset);
        Assert.AreEqual(7, aliceSend.Messages[0].Flags);
        CollectionAssert.AreEqual(new[] { bob.UserId }, aliceSend.Messages[0].Ats);

        // Enable member messaging -> Bob sends 2 messages (offsets 3, 4)
        var enableSend = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PutAsJsonAsync($"/api/threads/{group.Id}", new UpdateThreadRequest
            {
                AllowMembersSendMessages = true
            }));
        Assert.AreEqual(Code.ResultShown, enableSend.Code);

        var bobSend = await ReadProtocolAsync<SendMessageResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput { Content = "Bob reply 1" },
                    new PushMessageCommitInput { Content = "Bob latest reply" }
                ]
            }));
        Assert.AreEqual(Code.JobDone, bobSend.Code);
        Assert.AreEqual(3, bobSend.StartOffset);
        Assert.AreEqual(5, bobSend.TotalCount);

        // Range read (start=1, take=2) returns exact offsets 1 and 2
        var page = await ReadProtocolAsync<ThreadMessagesResponse>(
            await bob.Client.GetAsync($"/api/messages/{group.Id}?start=1&take=2"));
        Assert.AreEqual(Code.ResultShown, page.Code);
        Assert.AreEqual(5, page.TotalCount);
        Assert.AreEqual(1, page.StartOffset);
        Assert.HasCount(2, page.Messages);
        Assert.AreEqual(1, page.Messages[0].Offset);
        Assert.AreEqual("第二条中文消息 🚀", page.Messages[0].Content);
        Assert.AreEqual(DateTimeKind.Utc, page.Messages[0].SendTime.Kind);
        Assert.AreEqual(2, page.Messages[1].Offset);

        // Tail read (take=2) returns offsets 3 and 4
        var tail = await ReadProtocolAsync<ThreadMessagesResponse>(
            await alice.Client.GetAsync($"/api/messages/{group.Id}/tail?take=2"));
        Assert.AreEqual(Code.ResultShown, tail.Code);
        Assert.AreEqual(3, tail.StartOffset);
        Assert.AreEqual(5, tail.TotalCount);
        Assert.HasCount(2, tail.Messages);
        Assert.AreEqual("Bob latest reply", tail.Messages[1].Content);

        // Thread list reflects O(1) ArrayDb head summary & unread count accurately
        var aliceThreads = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
            await alice.Client.GetAsync("/api/threads"));
        Assert.IsNotNull(aliceThreads.Items);
        var summary = aliceThreads.Items.Single(t => t.Id == group.Id);
        Assert.AreEqual(5, summary.TotalMessageCount);
        Assert.AreEqual(3, summary.ReadMessageIndex);
        Assert.AreEqual(2, summary.UnreadCount);
        Assert.AreEqual("Bob latest reply", summary.LastMessagePreview);
        Assert.AreEqual(bob.UserId, summary.LastMessageSenderId);

        // Blocking in an existing DM prevents further messages
        var dm = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsync($"/api/threads/direct/{bob.UserId}", null));
        Assert.AreEqual(Code.ResultShown, dm.Code);
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.PostAsync($"/api/blocks/{bob.UserId}", null))).Code);
        var blockedDmSend = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{dm.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Should be blocked" }]
            }));
        Assert.AreEqual(Code.Unauthorized, blockedDmSend.Code);
    }

    [TestMethod]
    public async Task MultiplexedWebSocketSubscribePushMentionSwitchCatchUpAndKickIsolation()
    {
        // Unauthenticated WS upgrade is rejected
        using (var anonWs = new ClientWebSocket())
        {
            var wsUri = new Uri($"ws://localhost:{Http.BaseAddress!.Port}/api/ws");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Assert.ThrowsExactlyAsync<WebSocketException>(async () => await anonWs.ConnectAsync(wsUri, cts.Token));
        }

        using var alice = await CreateUserSessionAsync("wsalice");
        using var bob = await CreateUserSessionAsync("wsbob");
        using var charlie = await CreateUserSessionAsync("wschar");

        var groupA = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Group A" }));
        var groupB = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Group B" }));

        await SoftInviteAndJoinAsync(alice, bob, groupA.Id);
        await SoftInviteAndJoinAsync(alice, charlie, groupA.Id);
        await SoftInviteAndJoinAsync(alice, bob, groupB.Id);

        using var aliceWs = await ConnectWebSocketAsync(alice);
        using var bobWs = await ConnectWebSocketAsync(bob);
        using var charlieWs = await ConnectWebSocketAsync(charlie);

        // Ping/Pong & malformed JSON resilience
        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Ping });
        var pong = await ReceiveWsFrameAsync(aliceWs);
        Assert.AreEqual(WsFrameTypes.Pong, pong.Type);

        var badJsonBytes = Encoding.UTF8.GetBytes("{invalid-json");
        await aliceWs.SendAsync(badJsonBytes, WebSocketMessageType.Text, true, CancellationToken.None);
        var badFrameResp = await ReceiveWsFrameAsync(aliceWs);
        Assert.AreEqual(WsFrameTypes.Error, badFrameResp.Type);

        // Bob subscribes to Group A; Charlie stays unsubscribed (on thread list)
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = groupA.Id, Take = 50 });
        var bobSubA = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.Subscribed, bobSubA.Type);
        Assert.AreEqual(groupA.Id, bobSubA.ThreadId);
        Assert.AreEqual(0, bobSubA.TotalCount);

        // Alice pushes a message mentioning Charlie (while Alice is not subscribed to Group A -> tests outbox ack too)
        var commitId1 = Guid.NewGuid().ToString("D");
        await SendWsFrameAsync(aliceWs, new WsClientFrame
        {
            Type = WsFrameTypes.Push,
            ThreadId = groupA.Id,
            Commits = [new PushMessageCommitInput { Id = commitId1, Content = "Hello @charlie!", Ats = [charlie.UserId] }]
        });

        // Bob (viewing Group A) receives live 'messages' frame
        var bobMsg0 = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.Messages, bobMsg0.Type);
        Assert.AreEqual(groupA.Id, bobMsg0.ThreadId);
        Assert.AreEqual(0, bobMsg0.StartOffset);
        Assert.AreEqual(1, bobMsg0.TotalCount);
        Assert.IsNotNull(bobMsg0.Messages);
        Assert.AreEqual(commitId1, bobMsg0.Messages[0].Id);
        Assert.AreEqual("Hello @charlie!", bobMsg0.Messages[0].Content);

        // Charlie (not viewing Group A) receives 'thread_updated' with AtMe == true
        var charlieNotif = await ReceiveWsFrameAsync(charlieWs);
        Assert.AreEqual(WsFrameTypes.ThreadUpdated, charlieNotif.Type);
        Assert.AreEqual(groupA.Id, charlieNotif.ThreadId);
        Assert.AreEqual(1, charlieNotif.TotalCount);
        Assert.AreEqual(true, charlieNotif.AtMe);
        Assert.AreEqual(alice.UserId, charlieNotif.SenderId);

        // Alice receives thread_updated + direct messages confirmation for her outbox commit
        var aliceFrames = new List<WsServerFrame>
        {
            await ReceiveWsFrameAsync(aliceWs),
            await ReceiveWsFrameAsync(aliceWs)
        };
        var aliceAck = aliceFrames.Single(f => f.Type == WsFrameTypes.Messages);
        Assert.AreEqual(commitId1, aliceAck.Messages![0].Id);
        Assert.AreEqual(0, aliceAck.Messages[0].Offset);

        // Bob switches in O(1) on the SAME WebSocket from Group A to Group B
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = groupB.Id, Take = 50 });
        var bobSubB = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.Subscribed, bobSubB.Type);
        Assert.AreEqual(groupB.Id, bobSubB.ThreadId);

        // Alice sends message #1 to Group A -> Bob (now viewing Group B) receives thread_updated (not messages)
        var restSend = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{groupA.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Missed while in Group B" }]
            }));
        Assert.AreEqual(Code.JobDone, restSend.Code);

        var bobUpdateA = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.ThreadUpdated, bobUpdateA.Type);
        Assert.AreEqual(groupA.Id, bobUpdateA.ThreadId);
        Assert.AreEqual(2, bobUpdateA.TotalCount);

        // Drain Charlie's update for message #1
        var charlieNotif2 = await ReceiveWsFrameAsync(charlieWs);
        Assert.AreEqual(WsFrameTypes.ThreadUpdated, charlieNotif2.Type);
        Assert.AreEqual(false, charlieNotif2.AtMe);

        // Bob switches back to Group A with start=1 -> catches up ONLY offset 1 in a single RTT!
        await SendWsFrameAsync(bobWs, new WsClientFrame
        {
            Type = WsFrameTypes.Subscribe,
            ThreadId = groupA.Id,
            Start = 1,
            Take = 50
        });
        var bobCatchUp = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.Subscribed, bobCatchUp.Type);
        Assert.AreEqual(1, bobCatchUp.StartOffset);
        Assert.AreEqual(2, bobCatchUp.TotalCount);
        Assert.IsNotNull(bobCatchUp.Messages);
        Assert.HasCount(1, bobCatchUp.Messages);
        Assert.AreEqual(1, bobCatchUp.Messages[0].Offset);
        Assert.AreEqual("Missed while in Group B", bobCatchUp.Messages[0].Content);

        // Bob marks Group A read via WebSocket -> unread drops to 0
        await SendWsFrameAsync(bobWs, new WsClientFrame
        {
            Type = WsFrameTypes.MarkRead,
            ThreadId = groupA.Id,
            ReadMessageIndex = 2
        });
        var readUpdated = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.ReadUpdated, readUpdated.Type);
        Assert.AreEqual(2, readUpdated.ReadMessageIndex);
        Assert.AreEqual(0, readUpdated.UnreadCount);

        // Charlie subscribes to Group A, then Alice kicks Charlie -> Charlie must NOT receive post-kick messages!
        await SendWsFrameAsync(charlieWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = groupA.Id, Take = 0 });
        var charlieSubA = await ReceiveWsFrameAsync(charlieWs);
        Assert.AreEqual(WsFrameTypes.Subscribed, charlieSubA.Type);

        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await alice.Client.DeleteAsync($"/api/threads/{groupA.Id}/members/{charlie.UserId}"))).Code);

        await alice.Client.PostAsJsonAsync($"/api/messages/{groupA.Id}", new SendMessagesRequest
        {
            Commits = [new PushMessageCommitInput { Content = "Secret after Charlie kicked" }]
        });

        // Bob receives it; Charlie receives a pong immediately with no leaked secret message before it
        var bobSecret = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.Messages, bobSecret.Type);
        Assert.AreEqual("Secret after Charlie kicked", bobSecret.Messages![0].Content);

        await SendWsFrameAsync(charlieWs, new WsClientFrame { Type = WsFrameTypes.Ping });
        var charliePong = await ReceiveWsFrameAsync(charlieWs);
        Assert.AreEqual(WsFrameTypes.Pong, charliePong.Type);
    }

    [TestMethod]
    public async Task GracefulShutdownFlushesArrayDbToDiskAndDissolveDeletesPartitionFiles()
    {
        using var alice = await CreateUserSessionAsync("persist");
        var storage = GetService<MessageStorageService>();
        var storageDir = storage.StorageDirectory;

        // Thread 1: will survive shutdown and be verified directly from disk
        var persistGroup = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Persist Check" }));
        // Thread 2: will be dissolved and its ArrayDb files must be deleted
        var dissolveGroup = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Dissolve Check" }));

        var expectedGuid = Guid.NewGuid();
        var send1 = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{persistGroup.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput
                    {
                        Id = expectedGuid.ToString("D"),
                        Content = "Must survive graceful container restart!",
                        Flags = 3
                    }
                ]
            }));
        Assert.AreEqual(Code.JobDone, send1.Code);

        var send2 = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{dissolveGroup.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Temporary message" }]
            }));
        Assert.AreEqual(Code.JobDone, send2.Code);

        var dissolveStruct = Path.Combine(storageDir, $"{MessageStorageService.DatabaseName}_{dissolveGroup.Id}_structure.dat");
        var dissolveString = Path.Combine(storageDir, $"{MessageStorageService.DatabaseName}_{dissolveGroup.Id}_string.dat");
        Assert.IsTrue(File.Exists(dissolveStruct));
        Assert.IsTrue(File.Exists(dissolveString));

        // Dissolve thread 2 -> ArrayDb partition files are removed from disk
        var dissolveResp = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.DeleteAsync($"/api/threads/{dissolveGroup.Id}"));
        Assert.AreEqual(Code.JobDone, dissolveResp.Code);
        Assert.IsFalse(File.Exists(dissolveStruct));
        Assert.IsFalse(File.Exists(dissolveString));

        // Stop host -> MessageStorageShutdownHostedService flushes write buffer & closes file handles
        await Server!.StopAsync();

        // Reopen ArrayDb directly on the same directory to confirm durable persistence on disk
        await using var reopened = new PartitionedObjectBucket<MessageInDatabaseEntity, int>(
            MessageStorageService.DatabaseName,
            storageDir,
            initialSizeIfNotExists: 64 * 1024,
            cachePageSize: 64 * 1024,
            maxCachedPagesCount: 4,
            hotCacheItems: 2,
            maxOpenPartitions: 256);

        Assert.AreEqual(1, reopened.Count(persistGroup.Id));
        var persisted = reopened.Read(persistGroup.Id, 0);
        Assert.AreEqual(expectedGuid, persisted.MessageId);
        Assert.AreEqual(alice.UserId, persisted.GetSenderId());
        Assert.AreEqual("Must survive graceful container restart!", persisted.Content);
        Assert.AreEqual(3, persisted.Flags);
    }

    [TestMethod]
    public async Task TestWebSocketRejectsOversizedTransportFrameWithMessageTooBig()
    {
        using var alice = await CreateUserSessionAsync("wsoversize");
        using var aliceWs = await ConnectWebSocketAsync(alice);

        var chunk = Encoding.UTF8.GetBytes(new string('a', 64 * 1024));
        try
        {
            for (var i = 0; i < 5; i++)
            {
                await aliceWs.SendAsync(
                    chunk,
                    WebSocketMessageType.Text,
                    endOfMessage: i == 4,
                    CancellationToken.None);
            }
        }
        catch (WebSocketException)
        {
            // Server may close the socket immediately upon crossing the 256 KB limit.
        }

        var readBuffer = new byte[1024];
        var result = await aliceWs.ReceiveAsync(readBuffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(WebSocketMessageType.Close, result.MessageType);
        Assert.AreEqual(WebSocketCloseStatus.MessageTooBig, result.CloseStatus);
    }

    [TestMethod]
    public async Task PaginationMemberCacheInvalidationAndStripedStorageConfigWorkCleanly()
    {
        var storage = GetService<MessageStorageService>();
        Assert.AreEqual(MessageStorageService.DefaultMaxOpenPartitions, storage.MaxOpenPartitions);

        using var alice = await CreateUserSessionAsync("perf_a");
        using var bob = await CreateUserSessionAsync("perf_b");
        using var charlie = await CreateUserSessionAsync("perf_c");

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Perf Guild" }));
        await SoftInviteAndJoinAsync(alice, bob, group.Id);
        await SoftInviteAndJoinAsync(alice, charlie, group.Id);

        // SQL-pushed member pagination
        var allMembers = await ReadProtocolAsync<AiurCollection<ThreadMemberView>>(
            await alice.Client.GetAsync($"/api/threads/{group.Id}/members"));
        Assert.IsNotNull(allMembers.Items);
        Assert.HasCount(3, allMembers.Items);

        var pageMembers = await ReadProtocolAsync<AiurCollection<ThreadMemberView>>(
            await alice.Client.GetAsync($"/api/threads/{group.Id}/members?skip=1&take=1"));
        Assert.IsNotNull(pageMembers.Items);
        Assert.HasCount(1, pageMembers.Items);
        Assert.AreEqual(allMembers.Items.ElementAt(1).User.Id, pageMembers.Items.ElementAt(0).User.Id);

        // Connect Bob and Charlie via WS and populate ThreadMemberCacheService with a message
        using var bobWs = await ConnectWebSocketAsync(bob);
        using var charlieWs = await ConnectWebSocketAsync(charlie);
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = group.Id, Take = 50 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(bobWs)).Type);
        await SendWsFrameAsync(charlieWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = group.Id, Take = 50 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(charlieWs)).Type);

        var warmMsg = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "Warm cache" }]
            }));
        Assert.AreEqual(Code.JobDone, warmMsg.Code);
        Assert.AreEqual(WsFrameTypes.Messages, (await ReceiveWsFrameAsync(bobWs)).Type);
        Assert.AreEqual(WsFrameTypes.Messages, (await ReceiveWsFrameAsync(charlieWs)).Type);

        // Kick Bob -> cache invalidated immediately, Bob stops receiving broadcasts while Charlie still receives them
        var kickResp = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.DeleteAsync($"/api/threads/{group.Id}/members/{bob.UserId}"));
        Assert.AreEqual(Code.JobDone, kickResp.Code);

        var afterKick = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Content = "After kick" }]
            }));
        Assert.AreEqual(Code.JobDone, afterKick.Code);
        var charlieFrame = await ReceiveWsFrameAsync(charlieWs);
        Assert.AreEqual(WsFrameTypes.Messages, charlieFrame.Type);
        Assert.AreEqual("After kick", charlieFrame.Messages![0].Content);

        var bobReceivedAfterKick = false;
        try
        {
            _ = await ReceiveWsFrameAsync(bobWs, timeoutMs: 1000);
            bobReceivedAfterKick = true;
        }
        catch (OperationCanceledException)
        {
            // Expected: kicked user was detached and evicted from cached member list.
        }
        Assert.IsFalse(bobReceivedAfterKick, "Kicked user must not receive broadcasts after cache invalidation.");

        // Concurrent multi-thread appends under fixed striped locks
        var aliceUserId = alice.UserId;
        var concurrentTasks = Enumerable.Range(1, 16).Select(async threadOffset =>
        {
            var tid = group.Id + 1000 + threadOffset;
            for (var m = 0; m < 10; m++)
            {
                var entity = new MessageInDatabaseEntity
                {
                    PartitionId = tid,
                    MessageId = Guid.NewGuid(),
                    SenderIdBytes = MessageInDatabaseEntity.EncodeSenderId(aliceUserId),
                    SendTime = DateTime.UtcNow,
                    PreviewBytes = MessageInDatabaseEntity.EncodePreview($"Stripe {m}"),
                    Content = $"Stripe {m}"
                };
                await storage.AppendIdempotentAsync(tid, aliceUserId, [entity]);
            }

            return storage.GetCount(tid);
        });
        var counts = await Task.WhenAll(concurrentTasks);
        Assert.IsTrue(counts.All(c => c == 10));
    }

    [TestMethod]
    public async Task IdempotentMessageAppendDeduplicatesRestWsMixedBatchesPerSenderAndAcrossRestart()
    {
        using var alice = await CreateUserSessionAsync("idemp_a");
        using var bob = await CreateUserSessionAsync("idemp_b");

        var groupA = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Idemp A" }));
        var groupB = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Idemp B" }));
        await SoftInviteAndJoinAsync(alice, bob, groupA.Id);

        using var aliceWs = await ConnectWebSocketAsync(alice);
        using var bobWs = await ConnectWebSocketAsync(bob);

        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = groupA.Id, Take = 50 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(aliceWs)).Type);
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = groupA.Id, Take = 50 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(bobWs)).Type);

        // 1. REST send G1, then REST retry G1 -> same offset 0, TotalCount stays 1, original content preserved
        var g1 = Guid.NewGuid().ToString("D");
        var firstRest = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{groupA.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Id = g1, Content = "Original G1", Ats = [bob.UserId] }]
            }));
        Assert.AreEqual(Code.JobDone, firstRest.Code);
        Assert.AreEqual(0, firstRest.StartOffset);
        Assert.AreEqual(1, firstRest.TotalCount);
        Assert.AreEqual(0, (await ReceiveWsFrameAsync(aliceWs)).StartOffset);
        Assert.AreEqual(0, (await ReceiveWsFrameAsync(bobWs)).StartOffset);

        var retryRest = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{groupA.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Id = g1, Content = "Mutated retry G1" }]
            }));
        Assert.AreEqual(Code.JobDone, retryRest.Code);
        Assert.AreEqual(0, retryRest.StartOffset);
        Assert.AreEqual(1, retryRest.TotalCount);
        Assert.HasCount(1, retryRest.Messages);
        Assert.AreEqual(0, retryRest.Messages[0].Offset);
        Assert.AreEqual("Original G1", retryRest.Messages[0].Content);

        // 2. WS pure duplicate push while subscribed to active thread -> Alice reconciled directly, Bob receives zero duplicate broadcast
        await SendWsFrameAsync(aliceWs, new WsClientFrame
        {
            Type = WsFrameTypes.Push,
            ThreadId = groupA.Id,
            Commits = [new PushMessageCommitInput { Id = g1, Content = "WS retry G1" }]
        });
        var aliceDupAck = await ReceiveWsFrameAsync(aliceWs);
        Assert.AreEqual(WsFrameTypes.Messages, aliceDupAck.Type);
        Assert.AreEqual(1, aliceDupAck.TotalCount);
        Assert.IsNotNull(aliceDupAck.Messages);
        Assert.HasCount(1, aliceDupAck.Messages);
        Assert.AreEqual(g1, aliceDupAck.Messages[0].Id);
        Assert.AreEqual(0, aliceDupAck.Messages[0].Offset);
        Assert.AreEqual("Original G1", aliceDupAck.Messages[0].Content);

        // Confirm Bob received no duplicate frame before pong
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Ping });
        Assert.AreEqual(WsFrameTypes.Pong, (await ReceiveWsFrameAsync(bobWs)).Type);

        // 3. WS pure duplicate push while viewing Group B -> Alice still reconciled directly
        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = groupB.Id, Take = 50 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(aliceWs)).Type);
        await SendWsFrameAsync(aliceWs, new WsClientFrame
        {
            Type = WsFrameTypes.Push,
            ThreadId = groupA.Id,
            Commits = [new PushMessageCommitInput { Id = g1, Content = "Background retry G1" }]
        });
        var aliceBgAck = await ReceiveWsFrameAsync(aliceWs);
        Assert.AreEqual(WsFrameTypes.Messages, aliceBgAck.Type);
        Assert.AreEqual(0, aliceBgAck.Messages![0].Offset);
        Assert.AreEqual(1, aliceBgAck.TotalCount);

        // Switch Alice back to Group A
        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = groupA.Id, Take = 50 });
        Assert.AreEqual(WsFrameTypes.Subscribed, (await ReceiveWsFrameAsync(aliceWs)).Type);

        // 4. Mixed batch [G1 (existing), G2 (new), G2 (intra-batch dup)] -> ONLY G2 appended once at offset 1
        var g2 = Guid.NewGuid().ToString("D");
        await SendWsFrameAsync(aliceWs, new WsClientFrame
        {
            Type = WsFrameTypes.Push,
            ThreadId = groupA.Id,
            Commits =
            [
                new PushMessageCommitInput { Id = g1, Content = "Dup G1" },
                new PushMessageCommitInput { Id = g2, Content = "New G2" },
                new PushMessageCommitInput { Id = g2, Content = "Intra-batch dup G2" }
            ]
        });

        var bobG2 = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.Messages, bobG2.Type);
        Assert.AreEqual(2, bobG2.TotalCount);
        Assert.IsNotNull(bobG2.Messages);
        Assert.HasCount(1, bobG2.Messages);
        Assert.AreEqual(g2, bobG2.Messages[0].Id);
        Assert.AreEqual(1, bobG2.Messages[0].Offset);
        Assert.AreEqual("New G2", bobG2.Messages[0].Content);

        // Alice receives broadcast for G2 plus direct reconciliation frame for deduplicated G1 (and intra-batch dup G2)
        var aliceMixed1 = await ReceiveWsFrameAsync(aliceWs);
        var aliceMixed2 = await ReceiveWsFrameAsync(aliceWs);
        var seenOffsets = new[] { aliceMixed1, aliceMixed2 }
            .SelectMany(f => f.Messages!)
            .Select(m => (m.Id, m.Offset))
            .ToHashSet();
        Assert.IsTrue(seenOffsets.Contains((g1, 0)));
        Assert.IsTrue(seenOffsets.Contains((g2, 1)));

        // 5. Per-sender isolation: Bob sending Alice's G1 GUID must NOT deduplicate against Alice's commit
        var bobSameGuid = await ReadProtocolAsync<SendMessageResponse>(
            await bob.Client.PostAsJsonAsync($"/api/messages/{groupA.Id}", new SendMessagesRequest
            {
                Commits = [new PushMessageCommitInput { Id = g1, Content = "Bob reusing G1 guid" }]
            }));
        Assert.AreEqual(Code.JobDone, bobSameGuid.Code);
        Assert.AreEqual(2, bobSameGuid.StartOffset);
        Assert.AreEqual(3, bobSameGuid.TotalCount);
        Assert.AreEqual("Bob reusing G1 guid", bobSameGuid.Messages[0].Content);

        // 6. Cold-start restart warm-up: fresh MessageStorageService on same directory deduplicates G1 from tail
        var storageRoot = Path.GetDirectoryName(GetService<MessageStorageService>().StorageDirectory)!;
        await Server!.StopAsync();

        var freshConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = storageRoot })
            .Build();
        await using var freshStorage = new MessageStorageService(
            new StorageRootPathProvider(freshConfig),
            freshConfig,
            NullLogger<MessageStorageService>.Instance);

        var coldRetry = await freshStorage.AppendIdempotentAsync(
            groupA.Id,
            alice.UserId,
            [
                new MessageInDatabaseEntity
                {
                    PartitionId = groupA.Id,
                    MessageId = Guid.Parse(g1),
                    SenderIdBytes = MessageInDatabaseEntity.EncodeSenderId(alice.UserId),
                    SendTime = DateTime.UtcNow,
                    PreviewBytes = MessageInDatabaseEntity.EncodePreview("After restart"),
                    Content = "After restart"
                }
            ]);
        Assert.AreEqual(0, coldRetry.NewlyAppendedCount);
        Assert.AreEqual(1, coldRetry.DeduplicatedCount);
        Assert.AreEqual(3, coldRetry.TotalCount);
        Assert.IsTrue(coldRetry.Outcomes[0].WasDeduplicated);
        Assert.AreEqual(0, coldRetry.Outcomes[0].Offset);
        Assert.AreEqual("Original G1", coldRetry.Outcomes[0].Entity.Content);
    }

    [TestMethod]
    public async Task WriteBehindReadIndexPushDeviceRegistryAndShardedHubWorkCleanly()
    {
        var readIndexBuffer = GetService<ReadIndexWriteBehindService>();
        var pushRegistry = GetService<PushDeviceRegistryService>();
        var hub = GetService<KahlaRealtimeHub>();

        using var alice = await CreateUserSessionAsync("wb_a");
        using var bob = await CreateUserSessionAsync("wb_b");
        var aliceId = alice.UserId;
        var bobId = bob.UserId;

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest { Name = "Wave2 Hub" }));
        await SoftInviteAndJoinAsync(alice, bob, group.Id);

        // Send 3 messages -> Bob marks read via WS -> overlay returns 3 immediately before DB flush
        var sendResp = await ReadProtocolAsync<SendMessageResponse>(
            await alice.Client.PostAsJsonAsync($"/api/messages/{group.Id}", new SendMessagesRequest
            {
                Commits =
                [
                    new PushMessageCommitInput { Content = "M1" },
                    new PushMessageCommitInput { Content = "M2" },
                    new PushMessageCommitInput { Content = "M3" }
                ]
            }));
        Assert.AreEqual(Code.JobDone, sendResp.Code);
        Assert.AreEqual(3, sendResp.TotalCount);

        using var bobWs = await ConnectWebSocketAsync(bob);
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.MarkRead, ThreadId = group.Id, ReadMessageIndex = 2 });
        var readAck1 = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(WsFrameTypes.ReadUpdated, readAck1.Type);
        Assert.AreEqual(2, readAck1.ReadMessageIndex);
        Assert.AreEqual(1, readAck1.UnreadCount);

        // Monotonic coalescing: lower index cannot regress, higher index advances overlay immediately
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.MarkRead, ThreadId = group.Id, ReadMessageIndex = 1 });
        var readAckLower = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(2, readAckLower.ReadMessageIndex);

        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.MarkRead, ThreadId = group.Id, ReadMessageIndex = 3 });
        var readAck2 = await ReceiveWsFrameAsync(bobWs);
        Assert.AreEqual(3, readAck2.ReadMessageIndex);
        Assert.AreEqual(0, readAck2.UnreadCount);

        // Read-through consistency on /api/threads BEFORE periodic flush
        var bobThreadsBeforeFlush = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
            await bob.Client.GetAsync("/api/threads"));
        Assert.IsNotNull(bobThreadsBeforeFlush.Items);
        var bobSummary = bobThreadsBeforeFlush.Items.Single(t => t.Id == group.Id);
        Assert.AreEqual(3, bobSummary.ReadMessageIndex);
        Assert.AreEqual(0, bobSummary.UnreadCount);

        // Explicit flush persists coalesced ReadMessageIndex into relational DB
        await readIndexBuffer.FlushAsync();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var bobRel = await db.UserThreadRelations.AsNoTracking()
                .SingleAsync(r => r.ThreadId == group.Id && r.UserId == bobId);
            Assert.AreEqual(3, bobRel.ReadMessageIndex);
        }

        // PushDeviceRegistryService tracks Register and Delete accurately
        var regResp = await ReadProtocolAsync<AiurValue<long>>(
            await alice.Client.PostAsJsonAsync("/api/devices", new RegisterDeviceRequest
            {
                Name = "Wave2 Test Browser",
                PushEndpoint = "https://fcm.googleapis.com/fcm/send/wave2-test-endpoint",
                PushP256Dh = "BOrTestP256DhKey",
                PushAuth = "TestAuthSecret"
            }));
        Assert.AreEqual(Code.JobDone, regResp.Code);
        Assert.IsTrue(pushRegistry.UserMayHaveDevices(aliceId));

        var delResp = await ReadProtocolAsync<AiurResponse>(
            await alice.Client.DeleteAsync($"/api/devices/{regResp.Value}"));
        Assert.AreEqual(Code.JobDone, delResp.Code);
        Assert.IsFalse(pushRegistry.UserMayHaveDevices(aliceId));

        // Sharded KahlaRealtimeHub handles concurrent multi-thread broadcasts & detach cleanly
        var stressTasks = Enumerable.Range(1, 8).Select(async idx =>
        {
            var tid = group.Id + 2000 + idx;
            await hub.BroadcastTypingAsync(tid, aliceId, "Alice");
            await hub.BroadcastPresenceAsync([bobId, aliceId], aliceId, true);
            hub.DetachUserFromThread(bobId, tid);
            hub.RemoveThreadChannel(tid);
        });
        await Task.WhenAll(stressTasks);
    }
}

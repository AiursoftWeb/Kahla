using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Push;
using Newtonsoft.Json;

namespace Aiursoft.Kahla.Tests.IntegrationTests;

[TestClass]
public class KahlaStage9Tests : TestBase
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

        var html = await client.GetStringAsync("/Account/Register");
        var m = Regex.Match(html, @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(m.Success, "Missing CSRF token on /Account/Register");

        var userName = $"{prefix}-{Guid.NewGuid():N}"[..20];
        const string password = "Test-Password-123";
        var reg = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = $"{userName}@aiursoft.com",
            ["Password"] = password,
            ["ConfirmPassword"] = password,
            ["__RequestVerificationToken"] = m.Groups[1].Value
        }));
        Assert.AreEqual(HttpStatusCode.Found, reg.StatusCode);
        await AcceptCurrentLegalTermsAsync(client);

        var meJson = JsonConvert.DeserializeObject<Dictionary<string, object?>>(await client.GetStringAsync("/api/session/me"))!;
        return new UserSession(client, cookies, meJson["id"]!.ToString()!);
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

    private static async Task<WsServerFrame> ReceiveWsFrameAsync(ClientWebSocket ws, int timeoutMs = 4000)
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
                var json = Encoding.UTF8.GetString(ms.ToArray());
                return JsonConvert.DeserializeObject<WsServerFrame>(json, KahlaRealtimeHub.WireJsonSettings)!;
            }
        }
    }

    private static async Task<WsServerFrame> ReceiveUntilAsync(
        ClientWebSocket ws,
        Func<WsServerFrame, bool> predicate,
        int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var remaining = Math.Max(200, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
            var frame = await ReceiveWsFrameAsync(ws, remaining);
            if (predicate(frame))
            {
                return frame;
            }
        }

        throw new TimeoutException("Did not receive matching WebSocket frame before timeout.");
    }

    private static async Task<T> ReadProtocolAsync<T>(HttpResponseMessage response) where T : AiurResponse
    {
        var json = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {json}");
        return JsonConvert.DeserializeObject<T>(json)!;
    }

    [TestMethod]
    public async Task OnlinePresenceReflectsWebSocketAndRespectsHideOnlineStatusLiveToggle()
    {
        using var alice = await CreateUserSessionAsync("s9pa");
        using var bob = await CreateUserSessionAsync("s9pb");

        var dm = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsync($"/api/threads/direct/{bob.UserId}", null));
        Assert.AreEqual(false, dm.PeerUser?.IsOnline);

        using var aliceWs = await ConnectWebSocketAsync(alice);
        using var bobWs = await ConnectWebSocketAsync(bob);

        var onlineEvt = await ReceiveUntilAsync(
            aliceWs,
            f => f.Type == WsFrameTypes.Presence && f.UserId == bob.UserId);
        Assert.AreEqual(true, onlineEvt.IsOnline);

        var threadsWhileOnline = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
            await alice.Client.GetAsync("/api/threads"));
        var dmOnline = threadsWhileOnline.Items!.Single(t => t.Id == dm.Id);
        Assert.AreEqual(true, dmOnline.PeerUser?.IsOnline);

        // Bob enables stealth while keeping the WebSocket connected
        var hideResp = await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
            {
                EnableHideMyOnlineStatus = true
            }));
        Assert.AreEqual(Code.JobDone, hideResp.Code);

        var stealthEvt = await ReceiveUntilAsync(
            aliceWs,
            f => f.Type == WsFrameTypes.Presence && f.UserId == bob.UserId && f.IsOnline == false);
        Assert.AreEqual(false, stealthEvt.IsOnline);

        var threadsWhileHidden = await ReadProtocolAsync<AiurCollection<ThreadSummaryView>>(
            await alice.Client.GetAsync("/api/threads"));
        Assert.AreEqual(false, threadsWhileHidden.Items!.Single(t => t.Id == dm.Id).PeerUser?.IsOnline);

        // Bob turns stealth back off
        await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PutAsJsonAsync("/api/session/preferences", new UpdateChatPreferencesRequest
            {
                EnableHideMyOnlineStatus = false
            }));
        var backOnlineEvt = await ReceiveUntilAsync(
            aliceWs,
            f => f.Type == WsFrameTypes.Presence && f.UserId == bob.UserId && f.IsOnline == true);
        Assert.AreEqual(true, backOnlineEvt.IsOnline);

        // Bob disconnects -> Alice receives live offline event
        await bobWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        var offlineEvt = await ReceiveUntilAsync(
            aliceWs,
            f => f.Type == WsFrameTypes.Presence && f.UserId == bob.UserId && f.IsOnline == false);
        Assert.AreEqual(false, offlineEvt.IsOnline);

        await aliceWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
    }

    [TestMethod]
    public async Task TypingIndicatorBroadcastsToSubscribedPeersAndThrottles()
    {
        using var alice = await CreateUserSessionAsync("s9ta");
        using var bob = await CreateUserSessionAsync("s9tb");

        var group = await ReadProtocolAsync<ThreadDetailResponse>(
            await alice.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Typing Room",
                AllowDirectJoinWithoutInvitation = true
            }));
        var otherGroup = await ReadProtocolAsync<ThreadDetailResponse>(
            await bob.Client.PostAsJsonAsync("/api/threads/group", new CreateGroupThreadRequest
            {
                Name = "Unsubscribed Room",
                AllowDirectJoinWithoutInvitation = true
            }));
        Assert.AreEqual(Code.JobDone, (await ReadProtocolAsync<AiurResponse>(
            await bob.Client.PostAsync($"/api/threads/{group.Id}/join", null))).Code);

        using var aliceWs = await ConnectWebSocketAsync(alice);
        using var bobWs = await ConnectWebSocketAsync(bob);

        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = group.Id, Take = 0 });
        await ReceiveUntilAsync(aliceWs, f => f.Type == WsFrameTypes.Subscribed && f.ThreadId == group.Id);

        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Subscribe, ThreadId = group.Id, Take = 0 });
        await ReceiveUntilAsync(bobWs, f => f.Type == WsFrameTypes.Subscribed && f.ThreadId == group.Id);

        // First typing frame broadcasts to Bob
        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Typing, ThreadId = group.Id });
        var typingEvt = await ReceiveUntilAsync(
            bobWs,
            f => f.Type == WsFrameTypes.Typing && f.ThreadId == group.Id && f.UserId == alice.UserId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(typingEvt.DisplayName));

        // Second rapid typing frame within 2s is throttled; unsubscribed thread typing frame is ignored.
        // Wait briefly then send Bob a ping: server processes frames in order, so receiving Pong first proves no typing frame leaked.
        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Typing, ThreadId = group.Id });
        await SendWsFrameAsync(aliceWs, new WsClientFrame { Type = WsFrameTypes.Typing, ThreadId = otherGroup.Id });
        await Task.Delay(350);
        await SendWsFrameAsync(bobWs, new WsClientFrame { Type = WsFrameTypes.Ping });
        var nextFrame = await ReceiveWsFrameAsync(bobWs, timeoutMs: 3000);
        Assert.AreEqual(WsFrameTypes.Pong, nextFrame.Type, $"Expected rapid/unsubscribed typing frames to be suppressed, but got '{nextFrame.Type}'.");

        await aliceWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        await bobWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
    }
}

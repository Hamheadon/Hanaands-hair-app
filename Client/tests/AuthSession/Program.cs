global using Microsoft.Maui.Storage;
using System.Net;
using System.Text;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.Platforms.MacCatalyst;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Auth.OAuth2.Responses;

var token = new Token
{
    db_token = "expired", firebase_refresh_token = "refresh-old", firebase_user_id = "user", firebase_expires_at = 1,
    email = "test@example.invalid", password = "password-secret",
    access_token = "provider-secret", refresh_token = "provider-refresh"
};
FirebaseService.instance = new FirebaseService { personal_fb_token = token };
var handler = new FakeHandler(HttpStatusCode.OK, """{"id_token":"fresh","refresh_token":"refresh-new","user_id":"user","expires_in":"3600"}""");
using var client = new HttpClient(handler);
var results = await Task.WhenAll(token.RefreshAsync(client), token.RefreshAsync(client));
Check(results.All(x => x) && handler.Calls == 1, "Concurrent refreshes were not serialized");
Check(token.db_token == "fresh" && token.firebase_refresh_token == "refresh-new", "Firebase credentials were not updated");
string saved = SecureStorage.Default.Value!;
Check(saved.Contains("refresh-new") && !saved.Contains("password-secret") &&
    !saved.Contains("provider-secret") && !saved.Contains("provider-refresh"), "Unsafe session serialization");

var rejected = new Token { db_token = "old", firebase_refresh_token = "old-refresh", firebase_user_id = "user", firebase_expires_at = 1 };
using var rejectClient = new HttpClient(new FakeHandler(HttpStatusCode.BadRequest, "{}"));
Check(!await rejected.RefreshAsync(rejectClient) && rejected.db_token == "old", "A rejected refresh modified the session");

var wrongUser = new Token { db_token = "old", firebase_refresh_token = "old-refresh", firebase_user_id = "user", firebase_expires_at = 1 };
using var wrongClient = new HttpClient(new FakeHandler(HttpStatusCode.OK,
    """{"id_token":"other","refresh_token":"new","user_id":"other","expires_in":"3600"}"""));
try
{
    await wrongUser.RefreshAsync(wrongClient);
    throw new Exception("A refresh for a different user was accepted");
}
catch (InvalidOperationException) { }
Check(wrongUser.db_token == "old", "A mismatched user changed the session");

var stale = new Token { db_token = "old", firebase_refresh_token = "old-refresh", firebase_user_id = "user", firebase_expires_at = 1 };
FirebaseService.instance = new FirebaseService { personal_fb_token = stale };
var delayedHandler = new DelayedHandler();
using var delayedClient = new HttpClient(delayedHandler);
Task<bool> pendingRefresh = stale.RefreshAsync(delayedClient);
FirebaseService.instance = null;
await Token.ClearSessionAsync();
delayedHandler.Complete();
await pendingRefresh;
Check(SecureStorage.Default.Value is null, "A refresh restored a logged-out session");

const string legacyQueueKey = "hauseofh.guest-transfer.target";
var firstGuest = new Token { Type = TokenType.Improvised, firebase_user_id = "first-guest", firebase_refresh_token = "first-refresh" };
var nextGuest = new Token { Type = TokenType.Improvised, firebase_user_id = "next-guest", password = "guest-password" };
await SecureStorage.Default.SetAsync(legacyQueueKey, firstGuest.ToSecureJson());
await GuestTransferQueue.EnqueueAsync("target", nextGuest);
nextGuest.firebase_refresh_token = "latest-refresh";
await GuestTransferQueue.EnqueueAsync("target", nextGuest);
var queue = await GuestTransferQueue.ReadAsync("target");
Check(queue.Select(guest => guest.firebase_user_id).SequenceEqual(["first-guest", "next-guest"]) &&
    queue[1].firebase_refresh_token == "latest-refresh" && queue[1].password is null,
    "Adding a second guest lost the existing legacy transfer or stored duplicate or unsafe credentials");
Check((await GuestTransferQueue.ReadAsync("other-target")).Count == 0,
    "A pending transfer was exposed to a different destination");
await GuestTransferQueue.RemoveAsync("target", "next-guest");
queue = await GuestTransferQueue.ReadAsync("target");
Check(queue.Count == 1 && queue[0].firebase_refresh_token == "first-refresh",
    "Completing one transfer removed a different pending session");
await GuestTransferQueue.RemoveAsync("target", "first-guest");
Check(await SecureStorage.Default.GetAsync(legacyQueueKey) is null,
    "Completing the last transfer left guest credentials in storage");

var matchingReceiver = new VerifiedCodeReceiver(new FakeCodeReceiver(true));
var authRequest = new AuthorizationCodeRequestUrl(new Uri("https://example.invalid"));
var authResponse = await matchingReceiver.ReceiveCodeAsync(authRequest, CancellationToken.None);
Check(!string.IsNullOrEmpty(authRequest.State) && authResponse.State == authRequest.State,
    "Desktop OAuth did not verify the matching state");
var mismatchingReceiver = new VerifiedCodeReceiver(new FakeCodeReceiver(false));
try
{
    await mismatchingReceiver.ReceiveCodeAsync(new AuthorizationCodeRequestUrl(new Uri("https://example.invalid")), CancellationToken.None);
    throw new Exception("Desktop OAuth accepted a mismatched state");
}
catch (InvalidOperationException) { }
var loopback = new FakeLoopbackReceiver();
var loopbackRequest = new AuthorizationCodeRequestUrl(new Uri("https://example.invalid"))
{
    ClientId = "test-client",
    RedirectUri = loopback.RedirectUri,
    ResponseType = "code"
};
var loopbackResponse = await new VerifiedCodeReceiver(loopback).ReceiveCodeAsync(loopbackRequest, CancellationToken.None);
await loopback.BrowserRequest!;
Check(loopbackResponse.Code == "test-code" && loopbackResponse.State == loopbackRequest.State,
    "Desktop OAuth loopback callback failed");

var waitingLoopback = new FakeLoopbackReceiver(sendCallback: false);
using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
try
{
    await new VerifiedCodeReceiver(waitingLoopback).ReceiveCodeAsync(
        new AuthorizationCodeRequestUrl(new Uri("https://example.invalid"))
        {
            ClientId = "test-client",
            RedirectUri = waitingLoopback.RedirectUri,
            ResponseType = "code"
        }, cancelled.Token);
    throw new Exception("Desktop OAuth listener did not cancel");
}
catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
Console.WriteLine("Authentication session regressions passed");

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

sealed class FakeHandler(HttpStatusCode status, string body) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
sealed class DelayedHandler : HttpMessageHandler
{
    private readonly TaskCompletionSource<HttpResponseMessage> response = new();
    public void Complete() => response.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent("""{"id_token":"fresh","refresh_token":"new","user_id":"user","expires_in":"3600"}""")
    });
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => response.Task;
}
sealed class FakeCodeReceiver(bool matches) : ICodeReceiver
{
    public string RedirectUri => "http://127.0.0.1:1234/";
    public Task<AuthorizationCodeResponseUrl> ReceiveCodeAsync(AuthorizationCodeRequestUrl request, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthorizationCodeResponseUrl(new Dictionary<string, string>
        {
            ["state"] = matches ? request.State : "incorrect"
        }));
}
sealed class FakeLoopbackReceiver(bool sendCallback = true) : LocalServerCodeReceiver(
    "Sign-in test complete", CallbackUriChooserStrategy.ForceLoopbackIp)
{
    public Task? BrowserRequest { get; private set; }

    protected override bool OpenBrowser(string url)
    {
        if (sendCallback)
        {
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            string redirect = query["redirect_uri"] ?? throw new Exception("Missing redirect");
            string state = query["state"] ?? throw new Exception("Missing state");
            BrowserRequest = Task.Run(async () =>
            {
                using var client = new HttpClient();
                using var response = await client.GetAsync($"{redirect}?code=test-code&state={Uri.EscapeDataString(state)}");
                response.EnsureSuccessStatusCode();
            });
        }
        return true;
    }
}

namespace HauseOfH.Service
{
    public class FakeConfig { public string ApiKey = "test"; }
    public class FirebaseService
    {
        public static FirebaseService? instance;
        public static FakeConfig authConfig = new();
        public Token? personal_fb_token;
    }
}
namespace Microsoft.Maui.Storage
{
    public class SecureStorage
    {
        private readonly Dictionary<string, string> values = new();
        public static SecureStorage Default { get; } = new();
        public string? Value => values.GetValueOrDefault(Token.SecureStorageKey);
        public Task<string?> GetAsync(string key) => Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { values[key] = value; return Task.CompletedTask; }
        public bool Remove(string key) => values.Remove(key);
    }
}

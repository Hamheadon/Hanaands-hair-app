using HauseOfH.Service;
using Microsoft.Maui.ApplicationModel;
using SocketIOClient;

var service = new WebSocketService();
var delivered = 0;
service.MessageHandlers["chat_message"] = _ =>
{
    Check(MainThread.IsDispatching, "Message handler did not run on the UI dispatcher");
    delivered++;
};
await service.ConnectAsync("first");
var firstSocket = SocketIO.Last;
firstSocket.Receive("first", new Dictionary<string, object> { ["event"] = "chat_message" });
Check(delivered == 1, "Initial message was not delivered");
Check(firstSocket.AuthenticatedUsers.SequenceEqual(["first"]), "Initial authentication failed");

await service.DisconnectAsync();
Check(firstSocket.Disposed, "Disconnected socket was not disposed");
await service.ConnectAsync("first");
var secondSocket = SocketIO.Last;
secondSocket.Receive("first", new Dictionary<string, object> { ["event"] = "chat_message" });
Check(delivered == 2, "Handler was lost after reconnect");
Check(secondSocket.AuthenticatedUsers.SequenceEqual(["first"]), "Reconnection authenticated more than once");
secondSocket.Reconnect();
Check(secondSocket.AuthenticatedUsers.SequenceEqual(["first", "first"]), "Automatic reconnect did not reauthenticate");

await service.ConnectAsync("second");
var thirdSocket = SocketIO.Last;
firstSocket.Receive("first", new Dictionary<string, object> { ["event"] = "chat_message" });
thirdSocket.Receive("second", new Dictionary<string, object> { ["event"] = "chat_message" });
Check(delivered == 3, "Identity change delivered to the wrong handler");
Check(thirdSocket.AuthenticatedUsers.SequenceEqual(["second"]), "Changed identity was not authenticated");

thirdSocket.LoseConnection();
MainThread.Defer = true;
thirdSocket.Receive("second", new Dictionary<string, object> { ["event"] = "chat_message" });
await service.DisconnectAsync();
MainThread.Flush();
Check(delivered == 3, "A stale socket delivered a queued message after disconnect");
Check(thirdSocket.DisconnectCalls == 1 && thirdSocket.Disposed, "Disconnected reconnect attempt was not stopped");
await service.DisconnectAsync();
MainThread.Defer = false;

FirebaseService.getInstance().personal_fb_token.firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 2;
var timedService = new WebSocketService();
await timedService.ConnectAsync("timed");
var timedSocket = SocketIO.Last;
await Task.Delay(2700);
Check(timedSocket.AuthenticatedUsers.SequenceEqual(["timed", "timed"]),
    "An active socket did not refresh its authentication before the Firebase token expired");
await timedService.DisconnectAsync();

FirebaseService.getInstance().personal_fb_token.firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 2;
await timedService.ConnectAsync("reconnected");
var reconnectedSocket = SocketIO.Last;
FirebaseService.getInstance().personal_fb_token.firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3500;
reconnectedSocket.Reconnect();
await Task.Delay(2700);
Check(reconnectedSocket.AuthenticatedUsers.SequenceEqual(["reconnected", "reconnected"]),
    "An old authentication timer survived reconnection");
await timedService.DisconnectAsync();

FirebaseService.getInstance().personal_fb_token.firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 2;
await timedService.ConnectAsync("cancelled");
var cancelledSocket = SocketIO.Last;
await timedService.DisconnectAsync();
await Task.Delay(2700);
Check(cancelledSocket.AuthenticatedUsers.SequenceEqual(["cancelled"]),
    "A disconnected socket refreshed its authentication");
Console.WriteLine("Socket lifecycle regressions passed");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

namespace Firebase.Database { public class Placeholder { } }
namespace Firebase.Database.Query { public class Placeholder { } }
namespace HauseOfH.Model { public class Placeholder { } }
namespace HauseOfH.ViewModel { public class Placeholder { } }
namespace Microsoft.Maui.ApplicationModel
{
    public static class MainThread
    {
        private static readonly Queue<Action> Pending = new();
        public static bool Defer { get; set; }
        public static bool IsDispatching { get; private set; }
        public static void BeginInvokeOnMainThread(Action action)
        {
            if (Defer)
                Pending.Enqueue(action);
            else
                Invoke(action);
        }
        public static void Flush()
        {
            while (Pending.TryDequeue(out var action))
                Invoke(action);
        }
        private static void Invoke(Action action)
        {
            IsDispatching = true;
            try { action(); }
            finally { IsDispatching = false; }
        }
    }
}

namespace HauseOfH.Service
{
    public class FakeToken
    {
        public string db_token = "test-token";
        public long firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3500;
        public long creationTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }
    public class FakeFirebase
    {
        public FakeToken personal_fb_token = new();
        public Task<string> getDbToken()
        {
            if (personal_fb_token.firebase_expires_at <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                personal_fb_token.firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3500;
            return Task.FromResult(personal_fb_token.db_token);
        }
        public FakeFirebase Child(string _) => this;
        public Task<T> OnceSingleAsync<T>() =>
            Task.FromResult((T)(object)(typeof(T) == typeof(bool) ? true : "https://example.invalid"));
    }
    public class FirebaseService
    {
        private static readonly FakeFirebase Instance = new();
        public static FakeFirebase getInstance() => Instance;
        public static FakeFirebase instance_db() => Instance;
    }
}

namespace SocketIOClient.Transport { public enum TransportProtocol { WebSocket } }
namespace SocketIOClient
{
    public enum EngineIO { V4 }
    public class SocketIOOptions
    {
        public bool Reconnection { get; set; }
        public int ReconnectionAttempts { get; set; }
        public EngineIO EIO { get; set; }
        public int ReconnectionDelay { get; set; }
        public Transport.TransportProtocol Transport { get; set; }
    }
    public class SocketIOResponse
    {
        private readonly object value;
        public SocketIOResponse(object value) => this.value = value;
        public T GetValue<T>() => (T)value;
    }
    public class SocketIO
    {
        public static SocketIO Last;
        public bool Connected { get; private set; }
        public bool Disposed { get; private set; }
        public int DisconnectCalls { get; private set; }
        public List<string> AuthenticatedUsers { get; } = new();
        private readonly Dictionary<string, Action<SocketIOResponse>> handlers = new();
        public event EventHandler OnConnected;
        public event EventHandler<string> OnDisconnected;
        public SocketIO(string url, SocketIOOptions options) => Last = this;
        public void On(string name, Action<SocketIOResponse> handler) => handlers[name] = handler;
        public void Off(string name) => handlers.Remove(name);
        public Task ConnectAsync()
        {
            Connected = true;
            OnConnected?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
        public Task DisconnectAsync()
        {
            DisconnectCalls++;
            Connected = false;
            OnDisconnected?.Invoke(this, "disconnect");
            return Task.CompletedTask;
        }
        public void Dispose()
        {
            Disposed = true;
            handlers.Clear();
        }
        public Task EmitAsync(string name, params object[] data)
        {
            if (name == "fb_auth")
                AuthenticatedUsers.Add(((Dictionary<string, string>)data[0])["user_id"]);
            return Task.CompletedTask;
        }
        public void Receive(string name, object data)
        {
            if (handlers.TryGetValue(name, out var handler))
                handler(new SocketIOResponse(data));
        }
        public void Reconnect()
        {
            Connected = true;
            OnConnected?.Invoke(this, EventArgs.Empty);
        }
        public void LoseConnection() => Connected = false;
    }
}

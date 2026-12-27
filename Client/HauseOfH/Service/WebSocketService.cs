using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Text.Json;
using Firebase.Database;
using Firebase.Database.Query;
using System.Diagnostics;
using HauseOfH.Model;
using HauseOfH.ViewModel;
using Microsoft.Maui.ApplicationModel;
using SocketIOClient;

namespace HauseOfH.Service;

public class WebSocketService
{

    private SocketIO _socket;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly object _authRefreshLock = new();
    private CancellationTokenSource? _authRefreshCancellation;

    private async void OnConnected(object sender, EventArgs e)
    {
        if (sender is not SocketIO socket || !ReferenceEquals(socket, _socket))
            return;
        Debug.WriteLine("Connected to the server!");
        try
        {
            string userId = _socketUserId;
            if (await AuthenticateSocketAsync(socket, userId))
                StartAuthRefresh(socket, userId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to authenticate socket: {ex.GetType().Name}");
            await _connectionLock.WaitAsync();
            try
            {
                if (ReferenceEquals(socket, _socket))
                    await DisconnectCoreAsync();
            }
            catch (Exception disconnectError)
            {
                Debug.WriteLine($"Unable to disconnect socket: {disconnectError.GetType().Name}");
            }
            finally
            {
                _connectionLock.Release();
            }
        }
    }

    private async Task<bool> AuthenticateSocketAsync(SocketIO socket, string userId)
    {
        string? token = await FirebaseService.getInstance().getDbToken();
        if (!ReferenceEquals(socket, _socket) || !socket.Connected || _socketUserId != userId)
            return false;
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("The socket has no authenticated Firebase session.");
        await socket.EmitAsync("fb_auth", new Dictionary<string, string>
        {
            ["user_id"] = userId,
            ["token"] = token
        });
        return true;
    }

    private void StartAuthRefresh(SocketIO socket, string userId)
    {
        CancellationTokenSource next = new();
        CancellationTokenSource? previous;
        CancellationToken token = next.Token;
        lock (_authRefreshLock)
        {
            if (!ReferenceEquals(socket, _socket) || !socket.Connected)
            {
                next.Dispose();
                return;
            }
            previous = _authRefreshCancellation;
            _authRefreshCancellation = next;
        }
        previous?.Cancel();
        previous?.Dispose();
        _ = RefreshSocketAuthenticationAsync(socket, userId, token);
    }

    private void StopAuthRefresh()
    {
        CancellationTokenSource? previous;
        lock (_authRefreshLock)
        {
            previous = _authRefreshCancellation;
            _authRefreshCancellation = null;
        }
        previous?.Cancel();
        previous?.Dispose();
    }

    private async Task RefreshSocketAuthenticationAsync(SocketIO socket, string userId, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var session = FirebaseService.getInstance().personal_fb_token;
                long expiry = session.firebase_expires_at > 0
                    ? session.firebase_expires_at : session.creationTime + 3500;
                long delay = Math.Clamp(expiry - DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 1, 3500);
                await Task.Delay(TimeSpan.FromSeconds(delay), cancellationToken);
                if (!ReferenceEquals(socket, _socket) || !socket.Connected || _socketUserId != userId)
                    return;
                if (!await AuthenticateSocketAsync(socket, userId))
                    return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to refresh socket authentication: {ex.GetType().Name}");
            await _connectionLock.WaitAsync();
            try
            {
                if (ReferenceEquals(socket, _socket))
                    await DisconnectCoreAsync();
            }
            finally
            {
                _connectionLock.Release();
            }
        }
    }

    public ConcurrentDictionary<string, Action<object>> MessageHandlers = new();


    private string _socketUserId;

    public bool IsConnected => _socket is not null ? _socket.Connected : false;

    public async Task ConnectAsync(string user_id,  bool force_reconnect = false)
    {
        await _connectionLock.WaitAsync();
        try
        {
            if (IsConnected && !force_reconnect && _socketUserId == user_id)
            {
                Debug.WriteLine("Already connected to the WebSocket server.");
                return;
            }
            await DisconnectCoreAsync();
            Debug.WriteLine("Connecting to WebSocket server...");
            bool serverIsActive = await FirebaseService.instance_db().Child("server_data").Child("socket_active").OnceSingleAsync<bool>();
            if (!serverIsActive)
            {
                Debug.WriteLine("WebSocket server is not active.");
                return;
            }
            string url = await FirebaseService.instance_db().Child("server_data").Child("socket_server").OnceSingleAsync<string>();
            _socket = new SocketIO(url, new SocketIOOptions
                {
                    Reconnection = true,
                    ReconnectionAttempts = 5,
                    EIO = SocketIOClient.EngineIO.V4,
                    ReconnectionDelay = 1000,
                    Transport = SocketIOClient.Transport.TransportProtocol.WebSocket
                });
            _socket.OnDisconnected += (sender, e) =>
            {
                Debug.WriteLine("Disconnected from the server!");
            };

            MessageHandlers["auth_response"] = async data =>
            {
                try
                {
                    // var response = JsonSerializer.Deserialize<Dictionary<string, object>>(data.ToString());
                    Dictionary<string, object> response = data as Dictionary<string, object>;
                    if (response != null && response.ContainsKey("status") && response["status"].ToString() == "success")
                    {
                        Debug.WriteLine("Authentication successful.");
                    }
                    else
                    {
                        Debug.WriteLine("Authentication failed.");
                        await DisconnectAsync();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error processing auth_response: {ex.Message}");
                    Debug.WriteLine("Stack Trace: " + ex.StackTrace);
                }
            };
            SocketIO activeSocket = _socket;
            _socket.On(user_id, data =>
             {
                 //  Debug.WriteLine("Message from server: " + data.GetValue<Dictionary<string, object>>());
                 Dictionary<string, object> messageData = data.GetValue<Dictionary<string, object>>();
                 if (messageData == null)
                 {
                     Debug.WriteLine("Received null message data.");
                     return;
                 }
                 string _event = messageData.ContainsKey("event") ? messageData["event"].ToString() : "unknown_event";
                 if (MessageHandlers.TryGetValue(_event, out Action<object> handler))
                 {
                     MainThread.BeginInvokeOnMainThread(() =>
                     {
                         if (ReferenceEquals(activeSocket, _socket))
                             handler(messageData);
                     });
                 }
                 else
                 {
                     Debug.WriteLine($"No handler found for event: {_event}");
                 }
             });

            _socket.OnConnected += OnConnected;
            _socketUserId = user_id;
            await _socket.ConnectAsync();

        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error connecting to WebSocket server: {ex.Message}");
            Debug.WriteLine("Stack Trace: " + ex.StackTrace);
            await DisconnectCoreAsync();
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        await _connectionLock.WaitAsync();
        try
        {
            await DisconnectCoreAsync();
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    private async Task DisconnectCoreAsync()
    {
        if (_socket is null)
            return;
        SocketIO socket = _socket;
        _socket = null;
        StopAuthRefresh();
        socket.OnConnected -= OnConnected;
        if (!string.IsNullOrEmpty(_socketUserId))
            socket.Off(_socketUserId);
        try
        {
            await socket.DisconnectAsync();
        }
        finally
        {
            socket.Dispose();
        }
        Debug.WriteLine($"Disconnected {_socketUserId} from WebSocket server.");
    }
    public async Task SendMessage(string topic, Dictionary<string, object> message)
    {
        if (IsConnected)
        {
            await _socket.EmitAsync(topic, message);
            Debug.WriteLine($"Message sent to topic '{topic}': {message}");
        }
        else
        {
            Debug.WriteLine("Cannot send message, not connected to the server.");
        }
    }

    public async Task RefreshConnectionAsync(string user_id)
    {
        await ConnectAsync(user_id, true);
    }

}

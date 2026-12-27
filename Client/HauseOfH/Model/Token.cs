using System.Text.Json;
using System.Text.Json.Nodes;
using HauseOfH.Service;

namespace HauseOfH.Model;

public enum TokenType { Google, Improvised, Email, Apple }

public class Token
{
    private static readonly HttpClient Http = new();
    private static readonly SemaphoreSlim StorageLock = new(1, 1);
    private readonly SemaphoreSlim refreshLock = new(1, 1);
    public const string SecureStorageKey = "hauseofh.auth.session";

    public string? access_token { get; set; }
    public string? expires_in { get; set; }
    public string? id_token { get; set; }
    public string? refresh_token { get; set; }
    public string? firebase_refresh_token { get; set; }
    public string? firebase_user_id { get; set; }
    public long firebase_expires_at { get; set; }
    public string? scope { get; set; }
    public string? token_type { get; set; }
    public string? db_token { get; set; }
    public long creationTime { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public string? email { get; set; }
    public string? password { get; set; }
    public TokenType Type { get; set; } = TokenType.Google;

    public string toString() => $"expires: {expires_in}, token_type: {Type}";

    public bool isValid() =>
        !string.IsNullOrEmpty(db_token) &&
        DateTimeOffset.UtcNow.ToUnixTimeSeconds() < (firebase_expires_at > 0 ? firebase_expires_at : creationTime + 3500);

    public string ToSecureJson() => ToSecureNode().ToJsonString();

    internal JsonObject ToSecureNode()
    {
        JsonObject data = JsonSerializer.SerializeToNode(this)!.AsObject();
        data.Remove(nameof(password));
        data.Remove(nameof(access_token));
        data.Remove(nameof(id_token));
        data.Remove(nameof(refresh_token));
        return data;
    }

    public async Task SaveSessionAsync()
    {
        await StorageLock.WaitAsync();
        try
        {
            if (!ReferenceEquals(FirebaseService.instance?.personal_fb_token, this))
                throw new InvalidOperationException("The session changed while saving.");
            await SecureStorage.Default.SetAsync(SecureStorageKey, ToSecureJson());
        }
        finally
        {
            StorageLock.Release();
        }
    }

    public static async Task ClearSessionAsync()
    {
        await StorageLock.WaitAsync();
        try { SecureStorage.Default.Remove(SecureStorageKey); }
        finally { StorageLock.Release(); }
    }

    public Task<bool> refresh() => RefreshAsync(Http);

    internal async Task<bool> RefreshAsync(HttpClient client)
    {
        await refreshLock.WaitAsync();
        try
        {
            if (isValid())
                return true;
            string? refreshToken = firebase_refresh_token ?? (Type == TokenType.Apple ? refresh_token : null);
            if (string.IsNullOrWhiteSpace(refreshToken))
                return false;
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken
            });
            using HttpResponseMessage response = await client.PostAsync(
                $"https://securetoken.googleapis.com/v1/token?key={FirebaseService.authConfig.ApiKey}", content);
            if (response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized)
                return false;
            response.EnsureSuccessStatusCode();
            using JsonDocument result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string? idToken = result.RootElement.GetProperty("id_token").GetString();
            string? nextRefreshToken = result.RootElement.GetProperty("refresh_token").GetString();
            string? uid = result.RootElement.GetProperty("user_id").GetString();
            if (string.IsNullOrEmpty(idToken) || string.IsNullOrEmpty(nextRefreshToken) ||
                string.IsNullOrEmpty(uid) || (!string.IsNullOrEmpty(firebase_user_id) && firebase_user_id != uid) ||
                !long.TryParse(result.RootElement.GetProperty("expires_in").GetString(), out long lifetime) || lifetime <= 0)
                throw new InvalidOperationException("Firebase returned an invalid session.");
            db_token = idToken;
            firebase_refresh_token = nextRefreshToken;
            firebase_user_id = uid;
            firebase_expires_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(0, lifetime - 60);
            if (ReferenceEquals(FirebaseService.instance?.personal_fb_token, this))
                await SaveSessionAsync();
            return true;
        }
        finally
        {
            refreshLock.Release();
        }
    }
}

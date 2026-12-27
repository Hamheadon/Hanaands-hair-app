using System.Text.Json;
using System.Text.Json.Nodes;
using HauseOfH.Model;

namespace HauseOfH.Service;

internal static class GuestTransferQueue
{
    private static readonly SemaphoreSlim StorageLock = new(1, 1);

    internal static async Task EnqueueAsync(string targetUid, Token guest)
    {
        await StorageLock.WaitAsync();
        try
        {
            var pending = await ReadAsync(targetUid);
            pending.RemoveAll(item => item.firebase_user_id == guest.firebase_user_id);
            pending.Add(guest);
            await SaveAsync(targetUid, pending);
        }
        finally { StorageLock.Release(); }
    }

    internal static async Task RemoveAsync(string targetUid, string guestUid)
    {
        await StorageLock.WaitAsync();
        try
        {
            var pending = await ReadAsync(targetUid);
            pending.RemoveAll(item => item.firebase_user_id == guestUid);
            await SaveAsync(targetUid, pending);
        }
        finally { StorageLock.Release(); }
    }

    internal static async Task<List<Token>> ReadAsync(string targetUid)
    {
        string? json = await SecureStorage.Default.GetAsync(Key(targetUid));
        if (json is null)
            return [];

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        List<Token>? pending = root.ValueKind == JsonValueKind.Object
            ? [ReadGuest(root)]
            : root.Deserialize<List<Token>>();
        if (pending is null || pending.Any(item => !IsGuest(item)))
            throw new InvalidOperationException("The saved temporary transfer queue is incomplete.");
        return pending;
    }

    private static Token ReadGuest(JsonElement root) => root.Deserialize<Token>()
        ?? throw new InvalidOperationException("The saved temporary session is incomplete.");

    private static bool IsGuest(Token? token) =>
        token is { Type: TokenType.Improvised, firebase_user_id.Length: > 0 };

    private static async Task SaveAsync(string targetUid, List<Token> pending)
    {
        string key = Key(targetUid);
        if (pending.Count == 0)
            SecureStorage.Default.Remove(key);
        else
            await SecureStorage.Default.SetAsync(key, new JsonArray(pending.Select(item => item.ToSecureNode()).ToArray()).ToJsonString());
    }

    private static string Key(string targetUid) => "hauseofh.guest-transfer." + targetUid;
}

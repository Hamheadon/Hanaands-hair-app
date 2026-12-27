using System.Text.Json;

namespace HauseOfH.Model;

internal sealed record ChatSocketDelivery(string ChatId, ChatMessage Message)
{
    internal static ChatSocketDelivery? Parse(object data)
    {
        var payload = data is string json ? JsonSerializer.Deserialize<JsonElement>(json) : JsonSerializer.SerializeToElement(data);
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("chatID", out var chatId) || chatId.ValueKind != JsonValueKind.String ||
            !payload.TryGetProperty("sender_id", out var sender) || sender.ValueKind != JsonValueKind.String ||
            !payload.TryGetProperty("message", out var body) || body.ValueKind != JsonValueKind.Object)
            return null;

        var message = body.Deserialize<ChatMessage>();
        if (message is null || string.IsNullOrEmpty(message.messageID) || string.IsNullOrEmpty(message.chatID) ||
            string.IsNullOrEmpty(message.senderID) || message.chatID != chatId.GetString() || message.senderID != sender.GetString())
            return null;
        return new ChatSocketDelivery(message.chatID, message);
    }
}

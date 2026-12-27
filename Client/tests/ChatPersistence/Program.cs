using HauseOfH.Model;
using HauseOfH.Service;
using System.Globalization;

var database = FirebaseService.getInstance().db_client;
var chat = new Chat { CustomerID = "customer" };
database.FailAfterWrite = "/chatID";
await ExpectFailure(chat.Update());
string chatId = chat.chatID;
Check(!string.IsNullOrEmpty(chatId), "A failed creation did not retain its ID");
database.Values[$"chats/{chatId}/messages/existing"] = "existing";
await chat.Update();
Check(chat.chatID == chatId, "A retry created a different chat ID");
Check(Equals(database.Values[$"chats/{chatId}/CustomerID"], "customer")
    && Equals(database.Values[$"chats/{chatId}/chatID"], chatId), "Chat metadata was not stored as JSON strings");
Check(database.Values.ContainsKey($"chats/{chatId}/messages/existing"), "Chat retry overwrote existing messages");
var concurrentChat = new Chat { CustomerID = "customer" };
await concurrentChat.Update();
Check(concurrentChat.chatID == chatId, "Concurrent first messages created separate conversations");
Check(database.Values.ContainsKey($"chats/{chatId}/messages/existing"), "Concurrent creation overwrote existing messages");

var message = new ChatMessage("hello", "customer");
database.FailAfterWrite = "/messages/";
await ExpectFailure(chat.SendMessage(message));
string messageId = message.messageID;
long timestamp = message.creationStamp;
await chat.SendMessage(message);
Check(message.messageID == messageId && message.creationStamp == timestamp, "Message retry changed its identity");
Check(database.Values.Keys.Count(k => k.StartsWith($"chats/{chatId}/messages/")) == 2,
    "Message retry wrote a duplicate");
Check(chat.messages.Count == 1, "The retried message was not cached once");

var existing = new Chat { CustomerID = "customer", messages = new() { ["earlier"] = new ChatMessage { creationStamp = 100 } } };
var transferred = new Chat
{
    CustomerID = "customer", chatID = "old-embedded-id",
    messages = new() { ["latest"] = new ChatMessage { creationStamp = 200 }, ["older"] = new ChatMessage { creationStamp = 50 } }
};
var conversations = Chat.OrderConversations(new() { ["existing"] = existing, ["transferred"] = transferred });
Check(conversations.Select(thread => thread.chatID).SequenceEqual(["transferred", "existing"]),
    "Original and transferred chats were not kept separately, newest first, by their stored keys");
Check(transferred.LatestMessage() == transferred.messages["latest"], "The transferred chat preview did not use its newest message");
var socketPayload = new Dictionary<string, object> { ["chatID"] = chatId, ["sender_id"] = "customer", ["message"] = message };
var decodedPayload = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(
    System.Text.Json.JsonSerializer.Serialize(socketPayload));
Check(ChatSocketDelivery.Parse(socketPayload)?.Message.messageID == messageId &&
    ChatSocketDelivery.Parse(decodedPayload)?.Message.messageID == messageId, "Socket delivery did not decode the nested saved message");
socketPayload["chatID"] = "other-chat";
Check(ChatSocketDelivery.Parse(socketPayload) is null, "Socket delivery accepted a message from a different chat");
var today = new DateTime(2026, 1, 2);
var culture = CultureInfo.GetCultureInfo("en-GB");
Check(ChatTimestamp.Format(today.AddMinutes(1), today, culture) == "00:01" &&
      ChatTimestamp.Format(today.AddMinutes(-1), today, culture) == "Yesterday" &&
      ChatTimestamp.Format(today.AddDays(-2), today, culture) == "31/12/2025",
      "Chat timestamps did not use local calendar-day boundaries across a year change");
Console.WriteLine("Chat persistence regressions passed");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static async Task ExpectFailure(Task task)
{
    try { await task; }
    catch (IOException) { return; }
    throw new InvalidOperationException("The simulated write did not fail");
}

namespace Firebase.Database.Query { public class Placeholder { } }
namespace Firebase.Database
{
    public class FirebaseClient
    {
        private readonly FirebaseClient root;
        private readonly string path;
        public Dictionary<string, object> Values { get; } = new();
        public string FailAfterWrite { get; set; }
        public FirebaseClient() { root = this; path = ""; }
        private FirebaseClient(FirebaseClient root, string path) { this.root = root; this.path = path; }
        public FirebaseClient Child(string name) => new(root, string.IsNullOrEmpty(path) ? name : $"{path}/{name}");
        public Task PutAsync(string json) =>
            PutAsync(System.Text.Json.JsonSerializer.Deserialize<string>(json));
        public Task PutAsync<T>(T value)
        {
            root.Values[path] = value;
            if (root.FailAfterWrite is { } failure && path.Contains(failure))
            {
                root.FailAfterWrite = null;
                throw new IOException("Simulated lost write response");
            }
            return Task.CompletedTask;
        }
    }
}
namespace HauseOfH.Service
{
    public class FirebaseService
    {
        private static readonly FirebaseService Instance = new();
        public Firebase.Database.FirebaseClient db_client = new();
        public static FirebaseService getInstance() => Instance;
    }
    public static class ExtraFuncs
    {
        public static long todaysStamp() => 100;
    }
}

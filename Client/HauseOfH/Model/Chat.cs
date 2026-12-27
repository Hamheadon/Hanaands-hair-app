using System;
using System.Security.Cryptography;
using System.Text;
using HauseOfH.Service;
using Firebase.Database;
using Firebase.Database.Query;
namespace HauseOfH.Model
{
	public class Chat
	{


		public Dictionary<string, ChatMessage> messages { get; set; } = new Dictionary<string, ChatMessage>(); // Dictionary of messages in the chat, keyed by message ID

		public string CustomerID { get; set; } // ID of the customer, can be null for group chats

		public List<string> pinnedMessages { get; set; } = new List<string>(); // List of message IDs that are pinned in the chat

		public string chatID { get; set; } // Unique identifier for the chat

		public Dictionary<string, long> membersLastOpened { get; set; } = new Dictionary<string, long>(); // Dictionary to track when each member last opened the chat, keyed by user ID


		// TODO: Implement persistence of messages yet to be sent.

		public Chat()
		{
			// Default constructor for Firebase deserialization
			messages = new Dictionary<string, ChatMessage>();
		}

		internal ChatMessage? LatestMessage() => messages?.Values
			.Where(message => message is not null)
			.MaxBy(message => (message.creationStamp, message.messageID));

		internal static Chat[] OrderConversations(Dictionary<string, Chat>? matches)
		{
			if (matches is null)
				return [];
			foreach (var (id, chat) in matches)
				chat.chatID = id;
			return matches.Values.OrderByDescending(chat => chat.LatestMessage()?.creationStamp ?? 0)
				.ThenBy(chat => chat.chatID, StringComparer.Ordinal).ToArray();
		}

		public async Task Update()
		{
			FirebaseClient firebase = FirebaseService.getInstance().db_client;
			if (string.IsNullOrEmpty(chatID))
			{
				if (string.IsNullOrWhiteSpace(CustomerID))
					throw new InvalidOperationException("Conversation has no customer.");
				chatID = "customer_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CustomerID))).ToLowerInvariant();
			}
			await firebase.Child("chats").Child(chatID).Child("CustomerID").PutAsync<string>(CustomerID);
			await firebase.Child("chats").Child(chatID).Child("chatID").PutAsync<string>(chatID);
		}

		public async Task<ChatMessage> SendMessage(ChatMessage message)
		{
				if (string.IsNullOrEmpty(message.text) || string.IsNullOrEmpty(message.senderID))
				{
					throw new ArgumentException("Message text and sender ID cannot be empty.");
				}
				FirebaseClient firebase = FirebaseService.getInstance().db_client;

				if (message.creationStamp == 0)
					message.creationStamp = ExtraFuncs.todaysStamp();
				message.chatID = chatID; // Set the chat ID in the message object

				string new_message_id = message.messageID ?? (message.creationStamp + Guid.NewGuid().ToString());
				message.messageID = new_message_id;
				await firebase.Child("chats").Child(chatID).Child("messages").Child(new_message_id).PutAsync(message);
				messages ??= new Dictionary<string, ChatMessage>();
				messages[new_message_id] = message;
				return message;
		}

	}
}


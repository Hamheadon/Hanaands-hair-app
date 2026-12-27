using System;
using System.Diagnostics;
using HauseOfH.Service;
using Firebase.Database;
using Firebase.Database.Query;


namespace HauseOfH.Model
{

	// public enum MessageDeliveryStatus
	// {
	// 	sending,
	// 	sent,
	// 	delivered,
	// 	read,
	// }
	public class ChatMessage
	{
		public string text { get; set; }

		public string senderID { get; set; }

		public string? messageID { get; set; } // Unique identifier for the message, can be null if not yet sent

		public string? chatID { get; set; } // The ID of the chat this message belongs to

		

		public long creationStamp { get; set; }
		
		public ChatMessage()
		{
		}

		public ChatMessage(string text, string senderID)
		{
			this.text = text;
			this.senderID = senderID;
		}


	}
}


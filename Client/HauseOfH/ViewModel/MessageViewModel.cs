using System;
using HauseOfH.Model;
using HauseOfH.Service;
using CommunityToolkit.Mvvm.ComponentModel;
using Firebase.Database;
using Firebase.Database.Query;
namespace HauseOfH.ViewModel;

public enum MessageSendStatus
{
    Sending = 0,
    Sent = 1,
    Delivered = 2,
    Read = 3
}

public partial class MessageViewModel : BaseVM
{
    public ChatMessage _message;

    [ObservableProperty]
    public string messageText;
    [ObservableProperty]
    public string? profilePic;

    [ObservableProperty]
    public string? senderName;

    [ObservableProperty]
    public int sendStatus = (int)MessageSendStatus.Sending; // Default to Sending

    [ObservableProperty]
    public long timestamp;

    [ObservableProperty]
    public bool isSender;

    public MessageViewModel(ChatMessage message, CloudService accountCloudService)
        : base(accountCloudService)
    {
        _message = message;
        MessageText = message.text;
        Timestamp = message.creationStamp;
        IsSender = message.senderID == accountCloudService.currentUser.Uid;
        if (!IsSender)
        {
            SendStatus = (int)MessageSendStatus.Sent; // Default to Sent for received messages
        }
        else
        {
            if (string.IsNullOrEmpty(message.messageID))
            {
                SendStatus = (int)MessageSendStatus.Sending; // Default to Sending for sent messages
            }
            else
            {
                SendStatus = (int)MessageSendStatus.Sent; // Default to Sent if messageID is available
            }
        }
    }

    public async void FetchSenderName()
    {
        FirebaseClient db = FirebaseService.instance_db();
        if (!string.IsNullOrEmpty(_message.senderID))
        {
            User user = await db.Child("users").Child(_message.senderID).OnceSingleAsync<User>();
            if (user != null)
            {
                SenderName = user.Username;
            }
            else
            {
                SenderName = "Unknown User";
            }
        }
        else
        {
            SenderName = "Unknown User";
        }
    }

    public async void FetchProfilePic()
    {
        
        // vm.getUser().Uid = _message.senderID;
        ProfilePic = await cloudService.FetchUserProfileImage(_message.senderID);
        

    }
}

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Firebase.Database.Query;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.Views;

namespace HauseOfH.ViewModel;

public partial class ChatViewModel : BaseVM, IQueryAttributable
{
    public Chat _chat { get; private set; } = new();
    public static ChatViewModel? StackInstance { get; set; }

    [ObservableProperty] public string? chatImage;
    [ObservableProperty] public string chatDisplayName = "Chat";
    [ObservableProperty] public bool chatImageLoaded;
    [ObservableProperty] public bool hasUnreadMessages;
    [ObservableProperty] public int unreadMessagesCount;
    [ObservableProperty] public string messageText = string.Empty;
    [ObservableProperty] public bool entryFocused;
    [ObservableProperty] public MessageViewModel? lastMessage;

    public ObservableCollection<MessageViewModel> Messages { get; } = new();
    public ICommand SendMessageCommand { get; }
    private readonly INotificationsService _notificationsService;
    private readonly WebSocketService? _webSocketService;
    private readonly Chat? _customerSelection;
    private IDictionary<string, object> _query = new Dictionary<string, object>();
    private bool _initialized;
    private bool _creatingChat;
    private ChatMessage? _pendingMessage;

    public ChatViewModel(Chat chat, CloudService accountCloudService, INotificationsService notificationsService)
        : base(accountCloudService)
    {
        _chat = chat;
        _notificationsService = notificationsService;
        SendMessageCommand = new AsyncRelayCommand(SendMessage);
    }

    public ChatViewModel(CloudService accountCloudService, INotificationsService notificationsService, WebSocketService webSocketService)
        : base(accountCloudService)
    {
        _notificationsService = notificationsService;
        _webSocketService = webSocketService;
        SendMessageCommand = new AsyncRelayCommand(SendMessage);
    }

    internal ChatViewModel(CloudService accountCloudService, INotificationsService notificationsService,
        WebSocketService webSocketService, Chat customerSelection)
        : this(accountCloudService, notificationsService, webSocketService)
    {
        _customerSelection = customerSelection;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _query = new Dictionary<string, object>(query);
        _initialized = false;
    }

    private async Task InitializeQueryAsync(IDictionary<string, object> query)
    {
        if (_customerSelection is { } customerChat)
        {
            if (customerChat.CustomerID != cloudService.currentUser.Uid)
                throw new InvalidOperationException("The conversation does not belong to the current account.");
            if (string.IsNullOrEmpty(customerChat.chatID))
                _chat = customerChat;
            else
                await LoadChatForCurrentAccountAsync(customerChat.chatID);
        }
        else if (query.TryGetValue("chatId", out object? requested) && !string.IsNullOrWhiteSpace(requested?.ToString()))
        {
            await LoadChatForCurrentAccountAsync(requested.ToString()!);
        }
        else if (IsAdmin)
        {
            if (query.TryGetValue("chat", out object? value) && value is Chat selected)
                _chat = selected;
            else if (query.TryGetValue("userID", out value) && !string.IsNullOrWhiteSpace(value?.ToString()))
                await FindCustomerChatAsync(value.ToString()!);
            else
                throw new InvalidOperationException("No conversation was selected.");
        }
        else
        {
            await FindCustomerChatAsync(cloudService.currentUser.Uid);
        }

        if (query.TryGetValue("Image", out object? image) && image is string imagePath && !string.IsNullOrEmpty(imagePath))
        {
            ChatImage = imagePath;
            ChatImageLoaded = true;
        }
        await DoSetUps();
        _initialized = true;
    }

    private async Task LoadChatForCurrentAccountAsync(string chatId)
    {
        _chat = await cloudService.LoadAuthorizedChatAsync(chatId);
    }

    private async Task FindCustomerChatAsync(string customerId)
    {
        var matches = await LoadCustomerChatsAsync(customerId);
        _chat = matches.FirstOrDefault() ?? new Chat { CustomerID = customerId };
    }

    internal static async Task<Chat[]> LoadCustomerChatsAsync(string customerId)
    {
        var matches = await FirebaseService.instance_db().Child("chats").OrderBy("CustomerID")
            .EqualTo(customerId).OnceSingleAsync<Dictionary<string, Chat>>();
        return Chat.OrderConversations(matches);
    }

    public async Task InitializeAsync()
    {
        IsAdmin = cloudService.isAdmin;
        if (_initialized)
            return;
        if (!cloudService.loggedIn)
            throw new InvalidOperationException("No authenticated user is available.");
        await InitializeQueryAsync(_query);
    }

    public async Task DoSetUps(bool allow_cache = true)
    {
        await LoadChatDisplayNameAsync();
        LoadMessages();
    }

    internal async Task LoadChatDisplayNameAsync()
    {
        if (IsAdmin && !string.IsNullOrEmpty(_chat.CustomerID))
        {
            ChatDisplayName = await FirebaseService.instance_db().Child("users").Child(_chat.CustomerID)
                .Child("Username").OnceSingleAsync<string>() ?? "Unknown User";
        }
        else
            ChatDisplayName = "Chat with Owner";
    }

    internal void LoadMessages()
    {
        _chat.messages ??= new();
        _chat.membersLastOpened ??= new();
        string readKey = IsAdmin ? "admin" : cloudService.currentUser.Uid;
        _chat.membersLastOpened.TryGetValue(readKey, out long lastOpened);
        var messages = _chat.messages.Values.Where(m => m != null)
            .OrderBy(m => m.creationStamp).ThenBy(m => m.messageID).ToList();
        Messages.Clear();
        foreach (ChatMessage message in messages)
            Messages.Add(new MessageViewModel(message, cloudService));
        LastMessage = Messages.LastOrDefault();
        UnreadMessagesCount = messages.Count(m => m.senderID != cloudService.currentUser.Uid && m.creationStamp > lastOpened);
        HasUnreadMessages = UnreadMessagesCount > 0;
    }

    public async Task MarkReadAsync()
    {
        if (string.IsNullOrEmpty(_chat.chatID))
            return;
        string key = IsAdmin ? "admin" : cloudService.currentUser.Uid;
        long now = ExtraFuncs.todaysStamp();
        await FirebaseService.instance_db().Child("chats").Child(_chat.chatID)
            .Child("membersLastOpened").Child(key).PutAsync(now);
        _chat.membersLastOpened ??= new();
        _chat.membersLastOpened[key] = now;
        HasUnreadMessages = false;
        UnreadMessagesCount = 0;
    }

    public async Task GetChat(string chatId, bool allow_cache = true)
    {
        if (allow_cache && cloudService.chats_cache.TryGetValue(chatId, out Chat? cached))
            _chat = cached;
        else
            _chat = await FirebaseService.instance_db().Child("chats").Child(chatId).OnceSingleAsync<Chat>()
                ?? throw new InvalidOperationException("Conversation not found.");
        _chat.chatID = chatId;
    }

    public void ReceiveMessage(ChatMessage message)
    {
        if (string.IsNullOrEmpty(message.messageID) || message.chatID != _chat.chatID)
            return;
        _chat.messages ??= new();
        _chat.messages[message.messageID] = message;
        if (Messages.Any(existing => existing._message.messageID == message.messageID))
            return;
        var viewModel = new MessageViewModel(message, cloudService);
        int index = 0;
        while (index < Messages.Count &&
            (Messages[index].Timestamp < message.creationStamp ||
             (Messages[index].Timestamp == message.creationStamp &&
              string.CompareOrdinal(Messages[index]._message.messageID, message.messageID) < 0)))
            index++;
        Messages.Insert(index, viewModel);
        LastMessage = Messages.LastOrDefault();
        string readKey = IsAdmin ? "admin" : cloudService.currentUser.Uid;
        _chat.membersLastOpened ??= new();
        _chat.membersLastOpened.TryGetValue(readKey, out long lastOpened);
        if (message.senderID != cloudService.currentUser.Uid && message.creationStamp > lastOpened)
        {
            UnreadMessagesCount++;
            HasUnreadMessages = true;
        }
    }

    internal bool ReconcileChat(Chat snapshot)
    {
        if (snapshot.chatID != _chat.chatID)
        {
            if (!string.IsNullOrEmpty(_chat.chatID) || _chat.CustomerID != snapshot.CustomerID)
                return false;
            _chat = snapshot;
        }
        int previousCount = Messages.Count;
        foreach (var message in (snapshot.messages ?? []).Values.ToArray())
            if (message is not null)
                ReceiveMessage(message);
        return Messages.Count != previousCount;
    }

    public async Task SendMessage()
    {
        string text = MessageText?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return;
        if (!_initialized)
        {
            await Shell.Current.DisplayAlert("Chat", "The conversation is still loading. Please try again.", "OK");
            return;
        }

        ChatMessage message = _pendingMessage is { } pending && pending.text == text
            ? pending : new ChatMessage { text = text, senderID = cloudService.currentUser.Uid };
        _pendingMessage = message;
        try
        {
            if (string.IsNullOrEmpty(_chat.chatID))
            {
                _chat.CustomerID = IsAdmin ? _chat.CustomerID : cloudService.currentUser.Uid;
                if (string.IsNullOrEmpty(_chat.CustomerID))
                    throw new InvalidOperationException("Conversation has no customer.");
                _creatingChat = true;
            }
            if (_creatingChat)
            {
                await _chat.Update();
                _creatingChat = false;
                cloudService.chats_cache[_chat.chatID] = _chat;
            }
            await _chat.SendMessage(message);
            _pendingMessage = null;
            ReceiveMessage(message);
            if (MessageText?.Trim() == text)
                MessageText = string.Empty;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to save message: {ex}");
            await Shell.Current.DisplayAlert("Chat", "Message could not be sent. Please try again.", "OK");
            return;
        }

        try
        {
            if (_webSocketService is not null)
                await _webSocketService.SendMessage("chat_message", new Dictionary<string, object>
                {
                    ["target_user"] = IsAdmin ? _chat.CustomerID : "admin",
                    ["chatID"] = _chat.chatID,
                    ["message"] = message,
                    ["sender_id"] = cloudService.currentUser.Uid
                });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Message saved, but live delivery failed: {ex}");
        }
        try
        {
            string pageData = JsonSerializer.Serialize(new { chatId = _chat.chatID });
            await _notificationsService.PublishToUser(IsAdmin ? "From the Owner" : cloudService.currentUser.Username,
                message.text, new Dictionary<string, object> { ["page"] = nameof(ChatPage), ["pageData"] = pageData },
                user_id: _chat.CustomerID, toAdmin: !IsAdmin);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Message saved, but notification failed: {ex}");
        }
    }

    public async Task LoadChatProfilePic(bool forceRefresh = false)
    {
        if (!IsAdmin || string.IsNullOrEmpty(_chat.CustomerID))
            return;
        try
        {
            ChatImage = await cloudService.FetchUserProfileImage(_chat.CustomerID, forceRefresh);
            ChatImageLoaded = !string.IsNullOrEmpty(ChatImage);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to load chat profile image: {ex.Message}");
            ChatImageLoaded = false;
        }
    }
}

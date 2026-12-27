using System.Diagnostics;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

namespace HauseOfH.Views;

public partial class ChatGateWayPage : ContentPage
{
    private readonly CloudService cloudService;
    private readonly INotificationsService notificationsService;
    private readonly WebSocketService webSocketService;
    private readonly SemaphoreSlim navigationLock = new(1, 1);
    private string? listedCustomerId;
    public static ChatGateWayPage? CurrentInstance { get; private set; }

    public ChatGateWayPage(CloudService cloudService, INotificationsService notificationsService, WebSocketService webSocketService)
    {
        InitializeComponent();
        this.cloudService = cloudService;
        this.notificationsService = notificationsService;
        this.webSocketService = webSocketService;
        CurrentInstance = this;
    }

    private async void ContentPage_NavigatedTo(object? sender, NavigatedToEventArgs? e)
    {
        await OpenRolePageAsync();
    }

    public async Task ResetAsync()
    {
        await navigationLock.WaitAsync();
        try
        {
            listedCustomerId = null;
            ConversationList.IsVisible = false;
            Conversations.ItemsSource = null;
            if (Navigation.NavigationStack.Count > 1)
                await Navigation.PopToRootAsync(false);
        }
        finally
        {
            navigationLock.Release();
        }
        await OpenRolePageAsync();
    }

    private async Task OpenRolePageAsync()
    {
        await navigationLock.WaitAsync();
        try
        {
            if (!cloudService.loggedIn || Shell.Current?.CurrentPage != this)
                return;
            if (cloudService.isAdmin)
            {
                var page = new ChatsPage(cloudService, notificationsService, webSocketService);
                Shell.SetBackButtonBehavior(page, new BackButtonBehavior { IsEnabled = false, IsVisible = false });
                await Navigation.PushAsync(page, false);
                return;
            }
            string customerId = cloudService.currentUser?.Uid
                ?? throw new InvalidOperationException("No authenticated customer is available.");
            var chats = await ChatViewModel.LoadCustomerChatsAsync(customerId);
            if (!IsCurrentCustomer(customerId))
                return;
            if (chats.Length > 1)
            {
                listedCustomerId = customerId;
                Conversations.ItemsSource = chats.Select(chat => new ConversationChoice(chat, chat.LatestMessage())).ToArray();
                ConversationList.IsVisible = true;
                return;
            }
            ConversationList.IsVisible = false;
            await OpenConversationAsync(chats.FirstOrDefault() ?? new Chat { CustomerID = customerId }, showBackButton: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to open chat: {ex}");
            await DisplayAlert("Chat", "Unable to open chat. Please try again.", "OK");
        }
        finally
        {
            navigationLock.Release();
        }
    }
    private bool IsCurrentCustomer(string customerId) =>
        Shell.Current?.CurrentPage == this && cloudService.loggedIn && !cloudService.isAdmin &&
        cloudService.currentUser?.Uid == customerId;

    private async void Conversations_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not ConversationChoice selected)
            return;
        Conversations.SelectedItem = null;
        await navigationLock.WaitAsync();
        try
        {
            if (selected.Chat.CustomerID == listedCustomerId && IsCurrentCustomer(selected.Chat.CustomerID))
                await OpenConversationAsync(selected.Chat, showBackButton: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to open selected conversation: {ex.GetType().Name}");
            await DisplayAlertAsync("Chat", "Unable to open the conversation. Please try again.", "OK");
        }
        finally
        {
            navigationLock.Release();
        }
    }

    private Task OpenConversationAsync(Chat chat, bool showBackButton)
    {
        var viewModel = new ChatViewModel(cloudService, notificationsService, webSocketService, chat);
        var page = new ChatPage(viewModel, cloudService);
        if (!showBackButton)
            Shell.SetBackButtonBehavior(page, new BackButtonBehavior { IsEnabled = false, IsVisible = false });
        return Navigation.PushAsync(page, false);
    }
}

public sealed record ConversationChoice(Chat Chat, ChatMessage? LastMessage)
{
    public string Preview => string.IsNullOrWhiteSpace(LastMessage?.text) ? "No messages yet" : LastMessage.text;
    public string Timestamp => LastMessage is { creationStamp: > 0 and <= 253402300799 }
        ? DateTimeOffset.FromUnixTimeSeconds(LastMessage.creationStamp).ToLocalTime().ToString("g")
        : string.Empty;
}

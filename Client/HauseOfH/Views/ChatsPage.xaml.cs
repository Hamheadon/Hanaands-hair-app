using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

namespace HauseOfH.Views;

public partial class ChatsPage : ContentPage, ITopLevelPage
{
    public ObservableCollection<ChatViewModel> chats { get; } = new();
    public ObservableCollection<ChatViewModel> SearchChats { get; } = new();
    public static ChatsPage? CurrentInstance { get; private set; }
    public static bool inAuthTransition { get; set; }
    public static bool ShellInstanceInitialized { get; set; }
    public ICommand SelectChatCommand { get; }
    public ICommand ShowUsersCommand { get; }
    public ICommand RefreshChatsCommand { get; }

    private readonly CloudService cloudService;
    private readonly INotificationsService notificationsService;
    private bool isRefreshing;
    private bool isVisible;
    private bool refreshRequested;
    private int appearance;
    private string searchText = string.Empty;

    public ChatsPage(CloudService cloudService, INotificationsService notificationsService, WebSocketService webSocketService)
    {
        this.cloudService = cloudService;
        this.notificationsService = notificationsService;
        SelectChatCommand = new AsyncRelayCommand<ChatViewModel>(SelectChat);
        ShowUsersCommand = new AsyncRelayCommand(ShowUsersAsync);
        RefreshChatsCommand = new AsyncRelayCommand(RefreshChatsAsync);
        InitializeComponent();
        BindingContext = this;
        CurrentInstance = this;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        isVisible = true;
        cloudService.ChatMessageReceived -= OnChatMessageReceived;
        cloudService.ChatMessageReceived += OnChatMessageReceived;
        cloudService.ChatSnapshotReceived += OnChatSnapshotReceived;
        if (cloudService.isAdmin)
            await RefreshChatsAsync();
    }

    protected override void OnDisappearing()
    {
        isVisible = false;
        appearance++;
        cloudService.ChatMessageReceived -= OnChatMessageReceived;
        cloudService.ChatSnapshotReceived -= OnChatSnapshotReceived;
        base.OnDisappearing();
    }

    private async Task ShowUsersAsync()
    {
        if (!cloudService.isAdmin)
            return;
        try { await Shell.Current.GoToAsync(nameof(UsersPage)); }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to open customers: {ex}");
            await DisplayAlert("Chat", "Unable to open customers. Please try again.", "OK");
        }
    }

    public async Task RefreshChatsAsync()
    {
        var session = cloudService.authToken;
        int loadAppearance = appearance;
        if (!CanShowChats(session, loadAppearance))
        {
            refresh_view.IsRefreshing = false;
            return;
        }
        if (isRefreshing)
        {
            refreshRequested = true;
            return;
        }
        isRefreshing = true;
        try
        {
            loadingIndicator.IsRunning = chats.Count == 0;
            await cloudService.RefreshChats();
            if (!CanShowChats(session, loadAppearance))
                return;
            var loaded = new List<ChatViewModel>();
            foreach (Chat chat in cloudService.chats_cache.Values.OrderByDescending(chat => chat.LatestMessage()?.creationStamp ?? 0))
            {
                var viewModel = new ChatViewModel(chat, cloudService, notificationsService);
                viewModel.LoadMessages();
                loaded.Add(viewModel);
            }
            chats.Clear();
            foreach (var chat in loaded)
                chats.Add(chat);
            ApplySearch();
            _ = LoadChatProfilesAsync(loaded, session, loadAppearance);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to refresh chats: {ex}");
            if (CanShowChats(session, loadAppearance))
                await DisplayAlertAsync("Chat", "Unable to refresh conversations. Please try again.", "OK");
        }
        finally
        {
            loadingIndicator.IsRunning = false;
            refresh_view.IsRefreshing = false;
            isRefreshing = false;
            if (refreshRequested)
            {
                refreshRequested = false;
                await RefreshChatsAsync();
            }
        }
    }

    private bool CanShowChats(Token? session, int currentAppearance) =>
        isVisible && currentAppearance == appearance && cloudService.loggedIn && cloudService.isAdmin &&
        ReferenceEquals(session, cloudService.authToken);

    private async Task LoadChatProfilesAsync(List<ChatViewModel> loaded, Token? session, int currentAppearance)
    {
        foreach (var chat in loaded)
        {
            if (!CanShowChats(session, currentAppearance) || !chats.Contains(chat))
                return;
            try
            {
                await chat.LoadChatDisplayNameAsync();
            }
            catch (Firebase.Database.FirebaseException ex)
            {
                Debug.WriteLine($"Unable to load chat display name: {ex.GetType().Name}");
                chat.ChatDisplayName = "Unknown User";
            }
            if (!CanShowChats(session, currentAppearance) || !chats.Contains(chat))
                return;
            if (searchText.Length > 0)
                ApplySearch();
            await chat.LoadChatProfilePic();
        }
    }

    public async Task SelectChat(ChatViewModel? chat)
    {
        if (chat is null || !CanShowChats(cloudService.authToken, appearance))
            return;
        chatsCollection.SelectedItem = null;
        searchCollection.SelectedItem = null;
        try
        {
            await Shell.Current.GoToAsync(nameof(ChatPage), true, new Dictionary<string, object>
            {
                ["chat"] = chat._chat,
                ["Image"] = chat.ChatImage ?? string.Empty
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to open chat: {ex}");
            await DisplayAlert("Chat", "Unable to open the conversation. Please try again.", "OK");
        }
    }

    private async void OnChatMessageReceived(string chatId, ChatMessage message)
    {
        if (!CanShowChats(cloudService.authToken, appearance))
            return;
        if (isRefreshing)
            refreshRequested = true;
        var target = chats.FirstOrDefault(c => c._chat.chatID == chatId);
        if (target is null)
        {
            await RefreshChatsAsync();
            return;
        }
        target.ReceiveMessage(message);
        UpdateRowPosition(target);
    }

    private async void OnChatSnapshotReceived(Chat chat)
    {
        if (!CanShowChats(cloudService.authToken, appearance))
            return;
        if (isRefreshing)
            refreshRequested = true;
        var target = chats.FirstOrDefault(c => c._chat.chatID == chat.chatID);
        if (target is null)
        {
            await RefreshChatsAsync();
            return;
        }
        if (target.ReconcileChat(chat))
            UpdateRowPosition(target);
    }

    private void UpdateRowPosition(ChatViewModel target)
    {
        int oldIndex = chats.IndexOf(target);
        int newIndex = chats.Count(c => !ReferenceEquals(c, target) &&
            (c.LastMessage?.Timestamp ?? 0) > (target.LastMessage?.Timestamp ?? 0));
        if (newIndex != oldIndex)
            chats.Move(oldIndex, newIndex);
        ApplySearch();
    }

    private void SearchEntry_TextChanged(object sender, TextChangedEventArgs e)
    {
        searchText = e.NewTextValue?.Trim() ?? string.Empty;
        ApplySearch();
    }

    private void ApplySearch()
    {
        SearchChats.Clear();
        bool searching = searchText.Length > 0;
        if (searching)
            foreach (var chat in chats.Where(c => c.ChatDisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase)))
                SearchChats.Add(chat);
        searchCollection.IsVisible = searching;
        chatsCollection.IsVisible = !searching;
    }

    public void ShowChats() { Cover.ZIndex = 0; ChatsPageGrid.ZIndex = 1; }
    public void HideChats() { ChatsPageGrid.ZIndex = 0; Cover.ZIndex = 1; }
    public void DoSharedInit() => _ = RefreshChatsAsync();
    public void ContentPage_NavigatedTo(object? sender = null, NavigatedToEventArgs? e = null)
    {
        chatsCollection.SelectedItem = null;
        searchCollection.SelectedItem = null;
    }
    public void DoLogOutCleanUp()
    {
        refreshRequested = false;
        SearchChats.Clear();
        chats.Clear();
    }
}

using System.Collections.Specialized;
using System.Diagnostics;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

namespace HauseOfH.Views;

public partial class ChatPage : ContentPage
{
    private readonly CloudService cloudService;
    private ChatViewModel? observedViewModel;
    private bool isVisible;
    public static ChatPage? Instance;
    public static bool ShellInstanceInitialized;

    public ChatPage(ChatViewModel viewModel, CloudService cloudService)
    {
        InitializeComponent();
        this.cloudService = cloudService;
        BindingContext = viewModel;
        Instance = this;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        isVisible = true;
        cloudService.ChatMessageReceived += OnChatMessageReceived;
        cloudService.ChatSnapshotReceived += OnChatSnapshotReceived;
        ObserveBindingContext();
        if (BindingContext is not ChatViewModel viewModel)
            return;
        try
        {
            await viewModel.InitializeAsync();
            if (isVisible && ReferenceEquals(BindingContext, viewModel))
            {
                if (IsFocused)
                    await viewModel.MarkReadAsync();
                ScrollToBottom();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to open chat: {ex}");
            await DisplayAlert("Chat", "Unable to open the conversation. Please try again.", "OK");
        }
    }

    protected override void OnDisappearing()
    {
        isVisible = false;
        cloudService.ChatMessageReceived -= OnChatMessageReceived;
        cloudService.ChatSnapshotReceived -= OnChatSnapshotReceived;
        if (observedViewModel is not null)
            observedViewModel.Messages.CollectionChanged -= OnMessagesChanged;
        observedViewModel = null;
        base.OnDisappearing();
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (isVisible)
            ObserveBindingContext();
    }

    private void ObserveBindingContext()
    {
        if (observedViewModel is not null)
            observedViewModel.Messages.CollectionChanged -= OnMessagesChanged;
        observedViewModel = BindingContext as ChatViewModel;
        if (observedViewModel is not null)
            observedViewModel.Messages.CollectionChanged += OnMessagesChanged;
    }

    internal bool IsShowingChat(string chatId) =>
        isVisible && BindingContext is ChatViewModel viewModel && viewModel._chat.chatID == chatId;

    private bool IsFocused => isVisible && Shell.Current?.CurrentPage == this && Navigation.ModalStack.Count == 0;

    private async void OnChatSnapshotReceived(Chat chat)
    {
        if (isVisible && BindingContext is ChatViewModel viewModel && viewModel.ReconcileChat(chat) && IsFocused)
            await MarkReadAfterDeliveryAsync(viewModel);
    }

    private async void OnChatMessageReceived(string chatId, ChatMessage message)
    {
        if (BindingContext is not ChatViewModel viewModel || viewModel._chat.chatID != chatId)
            return;
        viewModel.ReceiveMessage(message);
        if (IsFocused)
            await MarkReadAfterDeliveryAsync(viewModel);
    }

    private static async Task MarkReadAfterDeliveryAsync(ChatViewModel viewModel)
    {
        try
        {
            await viewModel.MarkReadAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to update chat read status: {ex}");
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            ScrollToBottom();
    }

    public void ScrollToBottom()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (isVisible && BindingContext is ChatViewModel viewModel && viewModel.Messages.Count > 0)
                collection.ScrollTo(viewModel.Messages.Last(), position: ScrollToPosition.End, animate: true);
        });
    }

}

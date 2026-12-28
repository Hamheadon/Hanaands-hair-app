global using Microsoft.Maui.Controls;
global using Microsoft.Maui.Storage;
using HauseOfH;
using HauseOfH.Service;
using HauseOfH.Views;

await VerifyRecoveryAsync(failToLoad: false);
await VerifyRecoveryAsync(failToLoad: true);
VerifyNotificationDestinations();
var feed = new FeedPage();
feed.RaiseAppearing();
await feed.AlertShown.Task.WaitAsync(TimeSpan.FromSeconds(2));
if (feed.FeedIsRefreshing || feed.Announcements.Count != 0 || feed.LogoAnimating ||
    !Equals(feed.LogoSource, "logo.png"))
    throw new Exception("Feed failure left a spinner running or returned incomplete data");
FirebaseService.FailFeed = false;
feed.TriggerRefresh();
if (!feed.Announcements.Select(item => item.Text).SequenceEqual(["policy"]) || feed.FeedIsRefreshing)
    throw new Exception("Feed could not recover after the session/network failure");
FirebaseService.FailLogo = true;
feed.TriggerRefresh();
if (!feed.Announcements.Select(item => item.Text).SequenceEqual(["policy"]) || feed.FeedIsRefreshing || feed.LogoAnimating ||
    !Equals(feed.LogoSource, "logo.png"))
    throw new Exception("A missing logo prevented feed content or fallback from loading");
feed.NextPrompt = "new announcement";
feed.TriggerAdd();
if (FirebaseService.instance_db().Policies.Count != 1)
    throw new Exception("A customer was able to edit the feed");
Shell.Current = new AppShell(new CloudService { isAdmin = true }, new NotificationsService(), new WebSocketService());
FirebaseService.FailLogo = false;
feed.RaiseAppearing();
feed.TriggerAdd();
feed.NextPrompt = "changed";
feed.NextAction = "Edit";
feed.TriggerSelection(feed.Announcements[1]);
if (!FirebaseService.instance_db().Policies.SequenceEqual(["policy", "changed"]))
    throw new Exception("The owner could not add and edit an announcement");
feed.NextAction = "Remove";
feed.TriggerSelection(feed.Announcements[1]);
if (!FirebaseService.instance_db().Policies.SequenceEqual(["policy"]))
    throw new Exception("The owner could not remove an announcement");
Console.WriteLine("Startup recovery, notification destinations, and feed editing regressions passed");

static void VerifyNotificationDestinations()
{
    var chat = NotificationDestination.Parse(nameof(ChatPage),
        """{"chatId":"test-chat","new_message":{"messageID":"message-1","text":"Old payload","creationStamp":123}}""");
    if (chat is not { Route: nameof(ChatPage), Parameter: "chatId", Id: "test-chat" } ||
        NotificationDestination.Parse(nameof(ChatPage), """{"chatId":"test-chat"}""") != chat)
        throw new Exception("A chat notification did not preserve the selected conversation ID");
    var appointment = NotificationDestination.Parse(nameof(AppointmentDetails), """{"AppointmentID":"booking"}""");
    if (appointment is not { Parameter: "AppointmentID", Id: "booking" } ||
        NotificationDestination.Parse("//Feed", null) is not { Route: "//Feed", Parameter: null } ||
        NotificationDestination.Parse(nameof(MainPage), null) is not null)
        throw new Exception("A notification did not respect the supported route contract");
    foreach (string invalid in new[] { """{"chatId":"users/another"}""", """{"userID":"not-a-chat"}""", """{"chatId":123}""" })
    {
        try
        {
            NotificationDestination.Parse(nameof(ChatPage), invalid);
            throw new Exception("A malformed notification selected a chat");
        }
        catch (FormatException)
        {
        }
    }
}

static async Task VerifyRecoveryAsync(bool failToLoad)
{
    var cloud = new CloudService { FailToLoad = failToLoad };
    var shell = new AppShell(cloud, new NotificationsService(), new WebSocketService());
    Shell.Current = shell;
    shell.RaiseAppearing();
    var loading = shell.Navigation.ModalStack.Single() as LoadingPage
        ?? throw new Exception("Startup did not show its loading page");
    loading.RaiseAppearing();
    if (loading.StatusText != "Opening the app...")
        throw new Exception("Startup did not expose its final loading status");
    await shell.SignInReached.Task.WaitAsync(TimeSpan.FromSeconds(2));
    if (shell.Navigation.ModalStack.Count != 0 || shell.Navigation.ModalPushes != 1)
        throw new Exception("Returning from a rejected session reopened the startup modal");
    loading.RaiseAppearing();
    shell.RaiseAppearing();
    if (shell.Navigation.ModalPushes != 1 || cloud.LoadCalls != 1)
        throw new Exception("Shell reappearance retried the same rejected saved session");
}

namespace HauseOfH.Model
{
    public class Token
    {
        public string db_token = "revoked";
        public string firebase_refresh_token = "revoked-refresh";
        public string toString() => "test-session";
    }
}

namespace HauseOfH.Service
{
    public class FirebaseService
    {
        public static bool FailFeed = true;
        public static bool FailLogo;
        public static FirebaseService? instance;
        public static void CreateInstance(HauseOfH.Model.Token token) => instance = new();
        public static FirebaseService getInstance() => instance!;
        public static Firebase.Database.FirebaseClient instance_db() => getInstance().db_client;
        public static Task<T?> DoAutoHTTPRequest<T>(string endpoint, Dictionary<string, object> data, bool is_post,
            bool authenticate_user, bool suppress_errors) => Task.FromResult(default(T));
        public FakeStorage storage = new();
        public Firebase.Database.FirebaseClient db_client = new();
    }
    public class FakeStorage
    {
        public FakeStorage Child(string path) => this;
        public Task<string> GetDownloadUrlAsync() => FirebaseService.FailLogo
            ? Task.FromException<string>(new InvalidOperationException("Rejected saved session"))
            : Task.FromResult("https://example.invalid/logo.png");
    }
    public static class ExtraFuncs
    {
        public static Task downloadImage(string url, string path) => Task.CompletedTask;
    }
    public interface INotificationsService { }
    public class NotificationsService : INotificationsService { }
    public class WebSocketService { }
    public class CloudService
    {
        public bool loggedIn;
        public bool isAdmin { get; init; }
        public bool FailToLoad;
        public int LoadCalls;
        public HauseOfH.Model.Token authToken = new();
        public Task loadStoredData()
        {
            LoadCalls++;
            return FailToLoad ? Task.FromException(new IOException("Offline")) : Task.CompletedTask;
        }
        public Task DoAutoSignIn() => Task.CompletedTask;
        public Task CreateImprovisedAuth() { loggedIn = true; return Task.CompletedTask; }
    }
}

namespace HauseOfH.Views
{
    public partial class FeedPage
    {
        private readonly Image InfoImage = new() { IsAnimationPlaying = true };
        private readonly Label FeedHeading = new();
        private readonly RefreshView PoliciesRefreshView = new();
        private readonly CollectionView PoliciesCollectionView = new();
        private readonly VisualElement FeedEditor = new();
        public void TriggerAdd() => AddAnnouncement(this, EventArgs.Empty);
        public void TriggerSelection(FeedAnnouncement item) => AnnouncementSelected(this, new([item]));
        public bool FeedIsRefreshing => PoliciesRefreshView.IsRefreshing;
        public bool LogoAnimating => InfoImage.IsAnimationPlaying;
        public object? LogoSource => InfoImage.Source;
        public void TriggerRefresh()
        {
            PoliciesRefreshView.IsRefreshing = true;
            PoliciesRefreshView_Refreshing(this, EventArgs.Empty);
        }
        private void InitializeComponent() { }
    }
    public partial class LoadingPage
    {
        private readonly Label StartupStatusLabel = new();
        public string? StatusText => StartupStatusLabel.Text;
        private void InitializeComponent() => Appearing += Shell_Appearing;
    }
    public class HairDoDetailsPage { }
    public class NewHairDoPage { }
    public class CalendarPage { }
    public class NewAppointmentPage { }
    public class TimeSlotPage { }
    public class AppointmentDetails { }
    public class ChatPage { }
    public class NestedSettingsPage { }
    public class UsersPage { }
    public class MainPage { }
    public class ChatsPage { }
    public class NewUserPage { }
    public class HairDosPage
    {
        public static HairDosPage? CurrentInstance => null;
        public void ContentPage_NavigatedTo(object? sender, object? args) { }
    }
    public class ChatGateWayPage
    {
        public static ChatGateWayPage? CurrentInstance => null;
        public Task ResetAsync() => Task.CompletedTask;
    }
}

namespace HauseOfH
{
    public partial class AppShell
    {
        private readonly TabBar MainTabBar = new();
        private readonly ShellContent ChatsTab = new();
        private readonly ShellContent HairDosTab = new();
        private void InitializeComponent() => Appearing += Shell_Appearing;
    }
}

namespace Microsoft.Maui.Controls
{
    public class ContentPage
    {
        public Navigation Navigation => Shell.Current.Navigation;
        public object? BindingContext { get; set; }
        public TaskCompletionSource<string> AlertShown { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? NextPrompt { get; set; }
        public string? NextAction { get; set; }
        public event EventHandler? Appearing;
        public void RaiseAppearing() { OnAppearing(); Appearing?.Invoke(this, EventArgs.Empty); }
        protected virtual void OnAppearing() { }
        public Task DisplayAlert(string title, string message, string cancel)
        {
            AlertShown.TrySetResult(title);
            return Task.CompletedTask;
        }
        public Task DisplayAlertAsync(string title, string message, string cancel) => DisplayAlert(title, message, cancel);
        public Task<bool> DisplayAlertAsync(string title, string message, string accept, string cancel) => Task.FromResult(true);
        public Task<string?> DisplayPromptAsync(string title, string message, string accept, string cancel,
            int maxLength, string initialValue) => Task.FromResult(NextPrompt);
        public Task<string?> DisplayActionSheetAsync(string title, string cancel, string destruction, params string[] options) =>
            Task.FromResult(NextAction);
    }
    public class Shell : ContentPage
    {
        public static Shell Current = null!;
        public new Navigation Navigation { get; }
        public TaskCompletionSource SignInReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsEnabled { get; set; }
        public ShellItem CurrentItem { get; } = new();
        public Shell() => Navigation = new Navigation(this);
        public Task GoToAsync(string route) { SignInReached.TrySetResult(); return Task.CompletedTask; }
        protected virtual void OnNavigating(ShellNavigatingEventArgs args) { }
    }
    public class Navigation(Shell owner)
    {
        public List<ContentPage> ModalStack { get; } = new();
        public int ModalPushes { get; private set; }
        public Task PushModalAsync(ContentPage page, bool animated)
        {
            ModalPushes++;
            ModalStack.Add(page);
            return Task.CompletedTask;
        }
        public Task PopModalAsync()
        {
            ModalStack.RemoveAt(ModalStack.Count - 1);
            owner.RaiseAppearing();
            return Task.CompletedTask;
        }
        public Task PopToRootAsync() => Task.CompletedTask;
    }
    public class TabBar { public bool IsVisible { get; set; } public ShellContent? CurrentItem { get; set; } }
    public class ShellItem { public ShellSection CurrentItem { get; } = new(); }
    public class ShellSection { public ShellContent CurrentItem { get; } = new(); }
    public class ShellContent { public string Route => ""; public Navigation Navigation => Shell.Current.Navigation; }
    public static class Routing { public static void RegisterRoute(string route, Type type) { } }
    public enum ShellNavigationSource { ShellSectionChanged }
    public class ShellNavigatingEventArgs
    {
        public ShellNavigationSource Source { get; set; }
        public ShellNavigationState Target { get; } = new();
        public void Cancel() { }
    }
    public class ShellNavigationState { public Uri Location { get; } = new("test://route"); }
    public class Image { public bool IsAnimationPlaying { get; set; } public object? Source { get; set; } }
    public class Label { public string? Text { get; set; } }
    public class RefreshView { public bool IsRefreshing { get; set; } }
    public class VisualElement { public bool IsVisible { get; set; } }
    public class CollectionView { public object? SelectedItem { get; set; } public SelectionMode SelectionMode { get; set; } }
    public enum SelectionMode { None, Single }
    public class SelectionChangedEventArgs(IReadOnlyList<object> items) : EventArgs
    {
        public IReadOnlyList<object> CurrentSelection { get; } = items;
    }
    public class ImageSource { public static object FromFile(string path) => path; }
}

namespace Microsoft.Maui.Storage
{
    public static class FileSystem { public static string AppDataDirectory => Path.GetTempPath(); }
}
namespace Firebase.Database
{
    public class FirebaseClient
    {
        public List<string> Policies { get; private set; } = ["policy"];
        public FirebaseClient Child(string path) => this;
        public Task PutAsync<T>(T value)
        {
            if (value is List<string> policies)
                Policies = policies;
            return Task.CompletedTask;
        }
        public Task DeleteAsync()
        {
            Policies = [];
            return Task.CompletedTask;
        }
        public Task<T> OnceSingleAsync<T>() => HauseOfH.Service.FirebaseService.FailFeed
            ? Task.FromException<T>(new InvalidOperationException("Rejected saved session"))
            : Task.FromResult((T)(object)(
                typeof(T) == typeof(List<string>) ? Policies : "heading"));
    }
}
namespace Firebase.Database.Query { public class Placeholder { } }

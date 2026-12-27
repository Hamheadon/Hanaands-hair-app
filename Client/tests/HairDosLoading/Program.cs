using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.Views;
using HauseOfH.ViewModel;

var page = new HairDosPage(new CloudService());
FirebaseService.Fail = true;
page.ContentPage_NavigatedTo(page, new NavigatedToEventArgs());
Check(page.Alerts == 1 && !HairDosPage.IsLoadingHairDos && !HairDosPage.HairPageRefreshed,
    "Initial load failure was silent or prevented retry");

FirebaseService.Fail = false;
FirebaseService.Items = new() { ["first"] = new HairDo { ID = "first", Name = "First", Price = 10 } };
page.Refresh();
Check(!page.Refreshing && HairDosPage.HairPageRefreshed &&
    page.hairDosViewModels.Single().hairDo.ID == "first", "Retry did not load hairdos");

FirebaseService.Fail = true;
page.Refresh();
Check(!page.Refreshing && !HairDosPage.IsLoadingHairDos && page.Alerts == 2 &&
    page.hairDosViewModels.Single().hairDo.ID == "first", "Failed refresh lost cached hairdos or left a spinner");

FirebaseService.Fail = false;
FirebaseService.Items = new() { ["second"] = new HairDo { ID = "second", Name = "Second", Price = 20 } };
page.Refresh();
Check(!page.Refreshing && page.hairDosViewModels.Single().hairDo.ID == "second",
    "Refresh did not recover and replace the old catalogue");

var firstFetch = new TaskCompletionSource<Dictionary<string, HairDo>?>(TaskCreationOptions.RunContinuationsAsynchronously);
var secondFetch = new TaskCompletionSource<Dictionary<string, HairDo>?>(TaskCreationOptions.RunContinuationsAsynchronously);
var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
int calls = 0;
FirebaseService.Fetch = () =>
{
    if (Interlocked.Increment(ref calls) == 1)
        return firstFetch.Task;
    secondStarted.SetResult();
    return secondFetch.Task;
};
Task firstLoad = page.LoadHairDos();
Task secondLoad = page.LoadHairDos();
Check(calls == 1 && !secondLoad.IsCompleted, "Concurrent load returned without waiting");
firstFetch.SetResult(new() { ["first"] = new HairDo { ID = "first", Name = "First" } });
await firstLoad;
await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
Check(!secondLoad.IsCompleted && HairDosPage.IsLoadingHairDos, "Queued load did not remain active");
secondFetch.SetResult(null);
await secondLoad;
Check(!HairDosPage.IsLoadingHairDos && page.hairDosViewModels.Count == 0,
    "Empty catalogue was not applied after queued load");
FirebaseService.Fetch = null;
HairDosPage.HairPageRefreshed = false;
_ = new HairDosPage(new CloudService());
await page.LoadHairDos();
Check(!HairDosPage.HairPageRefreshed, "A different page marked the shell catalogue as loaded");

var activePage = new HairDosPage(new CloudService());
FirebaseService.Items = new() { ["first"] = new HairDo { ID = "first", Name = "First", Price = 10 } };
await activePage.LoadHairDos();
HairDoViewModel.newHairDo = new HairDoViewModel(new HairDo { ID = "new", Name = "New", Price = 20 }, new CloudService());
activePage.ContentPage_NavigatedTo(activePage, new NavigatedToEventArgs());
activePage.ApplyPriceFilter(15, 0);
Check(activePage.hairDosViewModels.Single().hairDo.ID == "new", "New item vanished or minimum-only price filter failed");
HairDoViewModel.DeletedHairDoID = "new";
activePage.ContentPage_NavigatedTo(activePage, new NavigatedToEventArgs());
activePage.RemoveFilters();
Check(activePage.hairDosViewModels.Single().hairDo.ID == "first", "Deleted item returned when filters changed");

activePage.Prompts.Enqueue("15");
activePage.Prompts.Enqueue("");
activePage.PriceFilterBtn_Clicked(activePage, EventArgs.Empty);
Check(activePage.currentIntValueFilterMin == 15 && activePage.currentIntValueFilterMax == 0,
    "Blank maximum was not accepted");
activePage.RemoveFilters();
activePage.Prompts.Enqueue("20");
activePage.Prompts.Enqueue("10");
int alertsBeforeInvalidPrice = activePage.Alerts;
activePage.PriceFilterBtn_Clicked(activePage, EventArgs.Empty);
Check(activePage.Alerts == alertsBeforeInvalidPrice + 1 && activePage.currentIntValueFilterMin == 0,
    "Invalid price range was accepted");
activePage.Prompts.Enqueue(null);
activePage.PriceFilterBtn_Clicked(activePage, EventArgs.Empty);
Check(activePage.Alerts == alertsBeforeInvalidPrice + 1, "Cancelling price input produced an error");

FirebaseService.Items = new()
{
    ["braids"] = new HairDo { ID = "braids", Name = "Classic Braids", Category = "Braids", Price = 30 },
    ["cheap"] = new HairDo { ID = "cheap", Name = "Classic Braids Mini", Category = "Braids", Price = 10 },
    ["twists"] = new HairDo { ID = "twists", Name = "Classic Twists", Category = "Twists", Price = 30 },
    ["modern"] = new HairDo { ID = "modern", Name = "Modern Braids", Category = "Braids", Price = 30 }
};
await activePage.LoadHairDos();
activePage.ApplyPriceFilter(20, 0);
activePage.Search("classic");
_ = new HairDosPage(new CloudService());
activePage.Prompts.Enqueue(" Braids ");
activePage.CategoryFilterBtn_Clicked(activePage, EventArgs.Empty);
Check(activePage.hairDosViewModels.Single().hairDo.ID == "braids",
    "Category input didn't combine with the initiating page's search and price");
activePage.CategoryFilterBtn_Clicked(activePage, EventArgs.Empty);
Check(activePage.CurrentCategroryFilter == "" && activePage.hairDosViewModels.Count == 2,
    "Tapping the active category didn't clear just that filter");
activePage.Prompts.Enqueue(null);
activePage.CategoryFilterBtn_Clicked(activePage, EventArgs.Empty);
Check(activePage.CurrentCategroryFilter == "" && activePage.hairDosViewModels.Count == 2 &&
    activePage.Alerts == alertsBeforeInvalidPrice + 1, "Cancelling category input changed filters or alerted");
Console.WriteLine("Hairdos loading and retry regressions passed");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

public class ContentPage
{
    public object? BindingContext { get; set; }
    public Navigation Navigation { get; } = new();
    public int Alerts { get; private set; }
    public Queue<string?> Prompts { get; } = new();
    public Task DisplayAlert(string title, string message, string cancel)
    {
        Alerts++;
        return Task.CompletedTask;
    }
    public Task DisplayAlertAsync(string title, string message, string cancel) => DisplayAlert(title, message, cancel);
    public Task<string?> DisplayPromptAsync(string title, string message, string accept, string cancel,
        string? placeholder = null, Keyboard? keyboard = null) => Task.FromResult(Prompts.Dequeue());
}
public class Navigation { public Task PopToRootAsync() => Task.CompletedTask; }
public class Shell
{
    public static Shell Current { get; } = new();
    private readonly ShellContent content = new();
    public ShellItem CurrentItem { get; }
    public Shell() => CurrentItem = new ShellItem(content);
    public T FindByName<T>(string name) => (T)(object)content;
    public Task GoToAsync(string route) => Task.CompletedTask;
    public Task GoToAsync(string route, bool animate, IDictionary<string, object> query) => Task.CompletedTask;
}
public class ShellItem(ShellContent content) { public ShellSection CurrentItem { get; } = new(content); }
public class ShellSection(ShellContent content) { public ShellContent CurrentItem { get; } = content; }
public class ShellContent { }
public class NavigatedToEventArgs : EventArgs { }
public class TextChangedEventArgs : EventArgs { public string? NewTextValue { get; set; } }
public class Keyboard { public static Keyboard Numeric { get; } = new(); }
public class Command<T>(Func<T, Task> action) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public async void Execute(object? parameter) => await action((T)parameter!);
}
public class ButtonStub { public string Text { get; set; } = ""; public bool IsVisible { get; set; } public bool IsEnabled { get; set; } }
public class EntryStub { public string? Text { get; set; } }
public class CollectionStub { public object? SelectedItem { get; set; } }
public class RefreshStub { public bool IsRefreshing { get; set; } }

namespace Firebase.Database.Query { public class Placeholder { } }
namespace CommunityToolkit.Mvvm.Input { public class Placeholder { } }
namespace HauseOfH.Model
{
    public class HairDo
    {
        public string ID { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Category { get; set; } = "";
        public float Price { get; set; }
    }
}
namespace HauseOfH.Service
{
    public class CloudService { public bool isAdmin; }
    public class FirebaseService
    {
        public static bool Fail;
        public static Dictionary<string, HairDo>? Items;
        public static Func<Task<Dictionary<string, HairDo>?>>? Fetch;
        public static FirebaseService getInstance(bool create_instance = false) => new();
        public DbStub db_client = new();
    }
    public class DbStub
    {
        public DbStub Child(string path) => this;
        public async Task<T> OnceSingleAsync<T>()
        {
            if (FirebaseService.Fail)
                throw new IOException("Simulated network failure");
            var items = FirebaseService.Fetch == null ? FirebaseService.Items : await FirebaseService.Fetch();
            return (T)(object?)items!;
        }
    }
}
namespace HauseOfH.ViewModel
{
    public class HairDoViewModel(HairDo value, CloudService cloud)
    {
        public static HairDoViewModel? newHairDo;
        public static string? DeletedHairDoID;
        public HairDo hairDo = value;
        public string HairDoImage = "image";
    }
}
namespace HauseOfH.Views
{
    public interface ITopLevelPage { }
    public class HairDoDetailsPage { }
    public class NewHairDoPage { }
    public partial class HairDosPage
    {
        private readonly RefreshStub hairDosRefreshView = new();
        private readonly CollectionStub hairDosCollectionView = new();
        private readonly ButtonStub CategoryFilterBtn = new(), PriceFilterBtn = new(), newHairDoButton = new();
        private readonly EntryStub searchBar = new();
        public bool Refreshing => hairDosRefreshView.IsRefreshing;
        public void Search(string text)
        {
            searchBar.Text = text;
            SearchEntry_TextChanged(searchBar, new TextChangedEventArgs { NewTextValue = text });
        }
        public void Refresh()
        {
            hairDosRefreshView.IsRefreshing = true;
            RefreshView_Refreshing(this, EventArgs.Empty);
        }
        private void InitializeComponent() { }
    }
}

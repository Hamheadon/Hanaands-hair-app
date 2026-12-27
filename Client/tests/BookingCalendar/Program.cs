using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

DateTime tomorrow = BusinessTime.Today.AddDays(1);
FirebaseService.Dates = [tomorrow.Ticks];
var vm = new CalendarViewModel(new CalendarService(), new CloudService());
vm.ApplyQueryAttributes(new Dictionary<string, object> {
    ["ReturningDate"] = true, ["ReturningTime"] = true,
    ["SelectedDate"] = tomorrow, ["HairDo"] = new HairDo(),
});
Check(FirebaseService.Reads == 1, "Blocked dates were not loaded for booking");
vm.SelectTimeCommand.Execute(null);
Check(Shell.Current.LastAlert == "Unavailable Date" && Shell.Current.NavigationCount == 0,
    "A blocked date was allowed");
await vm.ReturnToPreviousPage();
Check(Shell.Current.NavigationCount == 0, "A blocked date was confirmed");
vm.FocusDate = tomorrow.AddDays(1);
vm.SelectTimeCommand.Execute(null);
Check(Shell.Current.NavigationCount == 1, "An available date was rejected");

FirebaseService.Fail = true;
var failing = new CalendarViewModel(new CalendarService(), new CloudService());
failing.ApplyQueryAttributes(new Dictionary<string, object> {
    ["ReturningDate"] = true, ["ReturningTime"] = true, ["SelectedDate"] = tomorrow,
});
failing.SelectTimeCommand.Execute(null);
Check(Shell.Current.NavigationCount == 1 && Shell.Current.LastAlert == "Unavailable",
    "A failed blocked-date load allowed booking");
Console.WriteLine("Booking calendar blocked-date regressions passed");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

public interface IQueryAttributable { void ApplyQueryAttributes(IDictionary<string, object> query); }
public class Shell
{
    public static Shell Current { get; } = new();
    public string? LastAlert { get; private set; }
    public int NavigationCount { get; private set; }
    public Task DisplayAlert(string title, string message, string cancel) { LastAlert = title; return Task.CompletedTask; }
    public Task GoToAsync(string route, bool animate, IDictionary<string, object> query) { NavigationCount++; return Task.CompletedTask; }
}
namespace Plugin.Maui.Calendar.Models { public class EventCollection : Dictionary<DateTime, object> { } }
namespace CommunityToolkit.Mvvm.ComponentModel
{
    [AttributeUsage(AttributeTargets.Field)]
    public class ObservablePropertyAttribute : Attribute { }
}
namespace CommunityToolkit.Mvvm.Input
{
    public class AsyncRelayCommand(Func<Task> action) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) => await action();
    }
    public class AsyncRelayCommand<T>(Func<T, Task> action) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) => await action((T)parameter!);
    }
}
namespace HauseOfH.Model
{
    public class HairDo { }
    public class BookMark { public long StartTime { get; set; } }
    public class User { public string Uid { get; set; } = "customer"; }
}
namespace HauseOfH.Service
{
    public class CloudService { public User currentUser = new(); }
    public interface ICalendarService { Task<List<BookMark>> GetBookmarksByUser(string? uid); }
    public class CalendarService : ICalendarService
    {
        public Task<List<BookMark>> GetBookmarksByUser(string? uid) => Task.FromResult(new List<BookMark>());
    }
    public static class ExtraFuncs { public static DateTime FromUnixTimestamp(long value) => DateTime.UnixEpoch; }
    public class FirebaseService
    {
        public static List<long>? Dates;
        public static bool Fail;
        public static int Reads;
        public static FirebaseService getInstance() => new();
        public DbStub db_client = new();
    }
    public class DbStub
    {
        public DbStub Child(string path) => this;
        public Task<T> OnceSingleAsync<T>()
        {
            FirebaseService.Reads++;
            return FirebaseService.Fail ? Task.FromException<T>(new IOException("offline")) :
                Task.FromResult((T)(object?)FirebaseService.Dates!);
        }
    }
}
namespace HauseOfH.Views { public class TimeSlotPage { } }
namespace HauseOfH.ViewModel
{
    public class BaseVM(CloudService service) { protected CloudService cloudService = service; }
    public partial class CalendarViewModel
    {
        public bool IsReturningDate { get => isReturningDate; set => isReturningDate = value; }
        public bool ToReturnTime { get => toReturnTime; set => toReturnTime = value; }
        public string Title { get => title; set => title = value; }
        public string SelectedTimeComponent { get => selectedTimeComponent; set => selectedTimeComponent = value; }
        public DateTime FocusDate { get => focusDate; set => focusDate = value; }
        public bool OptionsDisabled { get => optionsDisabled; set => optionsDisabled = value; }
    }
}

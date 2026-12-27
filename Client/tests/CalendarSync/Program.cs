using EventKit;
using HauseOfH.Model;
using HauseOfH.Service;

foreach (bool mac in new[] { false, true })
{
    FirebaseService.Bookmarks = new()
    {
        ["one"] = new BookMark { ID = "one", Title = "One", StartTime = 1711845000, Duration = 90 },
        ["two"] = new BookMark { ID = "two", Title = "Two", StartTime = 1730615400, Duration = 30 }
    };
    EKEventStore.Saved.Clear();
    Shell.Current.Alerts = 0;
    EKEventStore.AllowAccess = true;
    ICalendarService service = mac
        ? new HauseOfH.Platforms.MacCatalyst.CalendarService(new CloudService())
        : new HauseOfH.Platforms.iOS.CalendarService(new CloudService());
    int firstRequest = EKEventStore.AccessRequests;
    await service.AddBookMarksToCalendar();
    Check(EKEventStore.AccessRequests == firstRequest + 1, "A single import asked for access more than once");
    Check(Shell.Current.Alerts == 0 && EKEventStore.Saved.Count == 2, "Events could not be saved");
    foreach (var (id, bookmark) in FirebaseService.Bookmarks)
    {
        var saved = EKEventStore.Saved.Single(e => e.Title == bookmark.Title);
        Check(saved.StartDate.Value.Kind == DateTimeKind.Utc &&
              new DateTimeOffset(saved.StartDate.Value).ToUnixTimeSeconds() == bookmark.StartTime &&
              new DateTimeOffset(saved.EndDate.Value).ToUnixTimeSeconds() == bookmark.StartTime + bookmark.Duration * 60,
            $"Event {id} changed instant");
        Check(bookmark.HasBeenAddedToCalendar, $"Event {id} was not marked as added");
    }
    await service.AddBookMarksToCalendar();
    Check(EKEventStore.Saved.Count == 2, "A completed import created duplicates");
    FirebaseService.Bookmarks.Clear();
    int requests = EKEventStore.AccessRequests;
    await service.AddBookMarksToCalendar();
    Check(EKEventStore.AccessRequests == requests, "Empty bookmarks requested calendar permission");
    FirebaseService.Bookmarks["denied"] = new BookMark { ID = "denied" };
    EKEventStore.AllowAccess = false;
    await service.AddBookMarksToCalendar();
    Check(Shell.Current.Alerts == 1 && EKEventStore.Saved.Count == 2 &&
          !FirebaseService.Bookmarks["denied"].HasBeenAddedToCalendar,
        "Denied access was not reported or modified the calendar");
}
Console.WriteLine("Apple calendar UTC and multiple-bookmark regressions passed");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

public class Shell
{
    public static Shell Current { get; } = new();
    public int Alerts { get; set; }
    public Task DisplayAlert(string title, string message, string cancel) { Alerts++; return Task.CompletedTask; }
}
namespace Firebase.Database.Query { public class Placeholder { } }
namespace EventKitUI { public class Placeholder { } }
namespace AuthenticationServices { public class Placeholder { } }
namespace Foundation
{
    public class NSError { public string LocalizedDescription => "test error"; }
    public class NSDate
    {
        public DateTime Value { get; private set; }
        public static explicit operator NSDate(DateTime value) => value.Kind == DateTimeKind.Unspecified
            ? throw new ArgumentException("DateTimeKind.Unspecified cannot be safely converted")
            : new NSDate { Value = value };
    }
}
namespace EventKit
{
    using Foundation;
    public enum EKEntityType { Event }
    public enum EKSpan { ThisEvent }
    public class EKEventStore : IDisposable
    {
        public static List<EKEvent> Saved { get; } = new();
        public static int AccessRequests { get; private set; }
        public static bool AllowAccess { get; set; } = true;
        private bool disposed;
        public object DefaultCalendarForNewEvents => new();
        public Task<Tuple<bool, NSError>> RequestAccessAsync(EKEntityType type) => GrantAccess();
        public Task<Tuple<bool, NSError>> RequestWriteOnlyAccessToEventsAsync() => GrantAccess();
        private static Task<Tuple<bool, NSError>> GrantAccess()
        {
            AccessRequests++;
            return Task.FromResult(Tuple.Create(AllowAccess, new NSError()));
        }
        public bool SaveEvent(EKEvent value, EKSpan span, out NSError error)
        {
            if (disposed) throw new ObjectDisposedException(nameof(EKEventStore));
            Saved.Add(value);
            error = new NSError();
            return true;
        }
        public void Dispose() => disposed = true;
    }
    public class EKEvent
    {
        public static EKEvent FromStore(EKEventStore store) => new();
        public string Title { get; set; } = "";
        public string Notes { get; set; } = "";
        public NSDate StartDate { get; set; } = null!;
        public NSDate EndDate { get; set; } = null!;
        public object Calendar { get; set; } = null!;
    }
}
namespace HauseOfH.Service
{
    public class User { public string Uid { get; set; } = "customer"; }
    public class CloudService { public User currentUser { get; set; } = new(); }
    public class FirebaseService
    {
        public static Dictionary<string, BookMark> Bookmarks { get; set; } = new();
        public static FirebaseService getInstance() => new();
        public DbStub db_client = new();
    }
    public class DbStub
    {
        public DbStub Child(string? name) => this;
        public Task<T> OnceSingleAsync<T>() => Task.FromResult((T)(object)FirebaseService.Bookmarks);
        public Task PutAsync(BookMark bookmark) => Task.CompletedTask;
    }
}

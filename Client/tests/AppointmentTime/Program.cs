using System.Reflection;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

var viewModel = new AppointmentTimeViewModel(new CloudService());
typeof(AppointmentTimeViewModel).GetField("selectedDate", BindingFlags.NonPublic | BindingFlags.Instance)!
    .SetValue(viewModel, new DateTime(2026, 3, 29));
typeof(AppointmentTimeViewModel).GetField("RelayedHairDo", BindingFlags.NonPublic | BindingFlags.Instance)!
    .SetValue(viewModel, new HairDo { Duration = 60 });
FirebaseService.Response = new AvailabilityResponse { Slots = [] };
await viewModel.FetchAppointmentsForSelectedDate();
long start = DateTimeOffset.Parse("2026-03-29T00:00:00Z").ToUnixTimeSeconds();
long end = DateTimeOffset.Parse("2026-03-29T23:00:00Z").ToUnixTimeSeconds();
Check(FirebaseService.Endpoint == $"appointments/availability?start={start}&end={end}",
    "Availability was not requested for the London clock-change day");

viewModel.SelectedTime = TimeSpan.FromMinutes(90);
await viewModel.ReturnToPreviousPage();
Check(Shell.Current.LastAlert == "Invalid time" && Shell.Current.LastQuery is null,
    "The skipped London time did not produce an explicit error");

viewModel.SelectedTime = TimeSpan.FromMinutes(150);
await viewModel.ReturnToPreviousPage();
Check(Shell.Current.LastQuery?["SelectedTime"] is DateTime selected
    && selected == new DateTime(2026, 3, 29, 2, 30, 0), "Valid London time was not returned");

Shell.Current.LastQuery = null;
long busy = DateTimeOffset.Parse("2026-03-29T01:15:00Z").ToUnixTimeSeconds();
FirebaseService.Response = new AvailabilityResponse { Slots = [new() { Start = busy, End = busy + 3600 }] };
await viewModel.FetchAppointmentsForSelectedDate();
await viewModel.ReturnToPreviousPage();
Check(Shell.Current.LastAlert == "Error" && Shell.Current.LastQuery is null,
    "An overlapping London appointment was allowed");
Check(AppointmentEmptyMessage.Format(AppointmentEmptyKind.Upcoming, "  Alex  ", true)
    == "Hey, Alex! You have no upcoming appointments.",
    "Upcoming appointments did not use the signed-in username");
Check(AppointmentEmptyMessage.Format(AppointmentEmptyKind.Past, "Alex", true)
    == "Hey, Alex! You have no past appointments.",
    "Past appointments did not use the signed-in username");
Check(AppointmentEmptyMessage.Format(AppointmentEmptyKind.Refunds, "Alex", true)
    == "Hey, Alex! You have no pending refund requests.",
    "Refund requests did not use the signed-in username");
Check(AppointmentEmptyMessage.Format(AppointmentEmptyKind.Upcoming, "Alex", false)
    == "Sign in to view your appointments.",
    "Signed-out appointments did not use the generic sign-in message");
Console.WriteLine("Appointment availability and clock-change regressions passed");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

public interface IQueryAttributable { void ApplyQueryAttributes(IDictionary<string, object> query); }
public class Shell
{
    public static Shell Current { get; } = new();
    public string? LastAlert { get; set; }
    public IDictionary<string, object>? LastQuery { get; set; }
    public Task DisplayAlert(string title, string message, string cancel)
    {
        LastAlert = title;
        return Task.CompletedTask;
    }
    public Task GoToAsync(string route, bool animate, IDictionary<string, object> query)
    {
        LastQuery = query;
        return Task.CompletedTask;
    }
}
namespace CommunityToolkit.Mvvm.ComponentModel
{
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class ObservablePropertyAttribute : Attribute { }
}
namespace CommunityToolkit.Mvvm.Input
{
    public class AsyncRelayCommand(Func<Task> action) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) => await action();
    }
}
namespace HauseOfH.Model
{
    public class HairDo { public string Name { get; set; } = "Style"; public int Duration { get; set; } }
}
namespace HauseOfH.Service
{
    public class CloudService { }
    public static class ExtraFuncs
    {
        public static DateTime FromUnixTimestamp(long value) => BusinessTime.FromUnixSeconds(value);
    }
    public static class FirebaseService
    {
        public static AvailabilityResponse? Response;
        public static string? Endpoint;
        public static Task<T?> DoAutoHTTPRequest<T>(string endpoint, bool authenticate_user = false)
        {
            Endpoint = endpoint;
            return Task.FromResult((T?)(object?)Response);
        }
    }
}
namespace HauseOfH.ViewModel
{
    public class BaseVM(CloudService cloudService) { }
    public partial class AppointmentTimeViewModel
    {
        public TimeSpan SelectedTime { get => selectedTime; set => selectedTime = value; }
        public string TimeSlotNote { get => timeSlotNote; set => timeSlotNote = value; }
    }
}

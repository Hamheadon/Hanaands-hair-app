using System;
using Plugin.Maui.Calendar.Models;
using HauseOfH.Service;
using HauseOfH.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using HauseOfH.Views;
using System.Diagnostics;
namespace HauseOfH.ViewModel;

public partial class CalendarViewModel : BaseVM, IQueryAttributable
{
    private readonly ICalendarService calendarService;

    [ObservableProperty]
    private bool isReturningDate;


    [ObservableProperty]
    public bool toReturnTime = false;

    private bool hasQuery = false;

    [ObservableProperty]
    public string title = "Calendar";

    [ObservableProperty]
    public string selectedTimeComponent;


    private HairDo RelayedHairDo;

    public EventCollection Events { get; set; }

    private List<long> BlackListedDates = new List<long>(); // Dates that are not available for booking
    private bool blockedDatesLoaded;

    [ObservableProperty]
    public DateTime focusDate = BusinessTime.Today;

    private DateTime selectedDateTime; // This holds the date and time combined

    private long _selectedTime;

    [ObservableProperty]
    public bool optionsDisabled = false;

    public ICommand ConfirmDateCommand => new AsyncRelayCommand(ReturnToPreviousPage);

    public ICommand DateSelectedCommand => new AsyncRelayCommand<DateTime>(async (date) =>
    {
        FocusDate = date;
        if (selectedDateTime != default && selectedDateTime.Date != date.Date)
        {
            selectedDateTime = default;
            SelectedTimeComponent = string.Empty;
        }
        if (!hasQuery)
        {
            return; // Do not proceed if no query has been applied
        }
        if (date.Date < BusinessTime.Today)
        {
            _selectedTime = 0; // Reset selected time if the date is in the past
            OptionsDisabled = true;
            await Shell.Current.DisplayAlert("Invalid Date", "You cannot select a date in the past.", "OK");
            return;
        }
        //Convert the selected date to a long timestamp then check if it is blacklisted. Ensure the date is at the start of the day
        long selectedDateTimestamp = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0).Ticks;
        if (BlackListedDates.Contains(selectedDateTimestamp))
        {
            _selectedTime = 0; // Reset selected time if the date is blacklisted
            OptionsDisabled = true;
            await ShowUnavailableDateAsync(date);
            return;
        }
        else
        {
            OptionsDisabled = false;
        }
    });

    public ICommand SelectTimeCommand => new AsyncRelayCommand(async () =>
    {
    if (!await IsSelectableBookingDate())
        return;
    await Shell.Current.GoToAsync(nameof(TimeSlotPage), true, new Dictionary<string, object>
        {
            { "SelectedDate", FocusDate }, {"HairDo", RelayedHairDo}
        });
    });






    public CalendarViewModel(ICalendarService calendarService, CloudService cloudService) : base(cloudService)
    {
        this.calendarService = calendarService;
        Events = new EventCollection();
#if !BOOKING_SANDBOX
        DoAsyncInit();
#endif
    }

    public async void DoAsyncInit()
    {
        await Task.Delay(100); // Wait for ApplyQueryAttributes to complete
        if (!hasQuery)
        {
            await LoadBookmarks();
        }
    }

    public async Task ReturnToPreviousPage()
    {
        if (ToReturnTime && !await IsSelectableBookingDate())
            return;
        if (ToReturnTime && (string.IsNullOrEmpty(SelectedTimeComponent)
            || selectedDateTime == default || selectedDateTime.Date != FocusDate.Date))
        {
            await Shell.Current.DisplayAlert("Error", "Please select a time before continuing.", "OK");
            return;
        }
        //Check if the selected date is in the past
        DateTime returnedDate = ToReturnTime ? selectedDateTime : FocusDate.Date;
        long selectedInstant = 0;
        if (ToReturnTime)
        {
            try
            {
                selectedInstant = BusinessTime.ToUnixSeconds(returnedDate);
            }
            catch (ArgumentException)
            {
                await Shell.Current.DisplayAlert("Invalid time",
                    "This London time is skipped or occurs twice because the clocks change. Please choose another time.", "OK");
                return;
            }
        }
        if ((ToReturnTime && selectedInstant <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            || (!ToReturnTime && returnedDate.Date < BusinessTime.Today))
        {
            await Shell.Current.DisplayAlert("Invalid Date", "You cannot return to a date in the past.", "OK");
            return;
        }
        Dictionary<string, object> return_query = new Dictionary<string, object>
        {
            { "SelectedDate", returnedDate }
        };
       
        await Shell.Current.GoToAsync("..", true, return_query);
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        try
        {
            Debug.WriteLine("Applying query attributes in CalendarViewModel");
            hasQuery = true;
            if (query.TryGetValue("SelectedTime", out var selectedTimeObj) && selectedTimeObj is DateTime selectedTime) // Signifies a return from the AppointmentTimePage
            {
               Debug.WriteLine($"Selected Time: {selectedTime.ToString("yyyy-MM-dd HH:mm:ss")}");
                selectedDateTime = selectedTime;
                SelectedTimeComponent = selectedDateTime.ToString("HH:mm");
                query.Clear();
                return;
            }
            if (query.TryGetValue("ReturningDate", out var returningDateObj) && returningDateObj is bool returningDate)
            {
                IsReturningDate = returningDate;
            }
            if (query.TryGetValue("ReturningTime", out var returningTimeObj) && returningTimeObj is bool returningTime)
            {
                ToReturnTime = returningTime;
            }
            if (query.TryGetValue("SelectedDate", out var selectedDateObj) && selectedDateObj is DateTime selectedDate)
            {
                FocusDate = selectedDate;
            }
            else
            {
                FocusDate = BusinessTime.Today;
            }
            if (query.TryGetValue("Description", out var descriptionObj) && descriptionObj is string description)
            {
                Title = description;
            }
            if (ToReturnTime || query.ContainsKey("FetchBlackList"))
            {
                await LoadBlackListedDates();
            }
            if (query.TryGetValue("HairDo", out var hairDoObj) && hairDoObj is HairDo hairDo)
            {
                RelayedHairDo = hairDo;
            }
            query.Clear(); // Clear the query after processing to avoid reprocessing
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error applying query attributes: {ex.Message}");
            Debug.WriteLine(ex.StackTrace);
            await Shell.Current.DisplayAlert("Error", "Failed to apply query attributes. Please try again.", "OK");
        }
        finally
        {
            hasQuery = true; // Set hasQuery to true after processing the query
        }
    }

    public async Task LoadBlackListedDates()
    {
        blockedDatesLoaded = false;
#if BOOKING_SANDBOX
        var availability = await BookingSandboxSession.ReadAvailabilityAsync(BusinessTime.Today);
        BlackListedDates = availability.BlockedDates
            ?? throw new InvalidOperationException("The sandbox blocked dates response was invalid.");
#else
        BlackListedDates = await FirebaseService.getInstance().db_client
            .Child("BlackListedDates")
            .OnceSingleAsync<List<long>>() ?? new List<long>();
#endif
        blockedDatesLoaded = true;
    }

    private async Task<bool> IsSelectableBookingDate()
    {
        if (!blockedDatesLoaded)
        {
            await Shell.Current.DisplayAlert("Unavailable", "Booking dates could not be loaded. Please return and try again.", "OK");
            return false;
        }
        if (FocusDate.Date < BusinessTime.Today || BlackListedDates.Contains(FocusDate.Date.Ticks))
        {
            await ShowUnavailableDateAsync(FocusDate);
            return false;
        }
        return true;
    }

    private static async Task ShowUnavailableDateAsync(DateTime date)
    {
        string message = "The selected date is not available for booking.";
#if !BOOKING_SANDBOX
        if (date.Date >= BusinessTime.Today)
        {
            var response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, System.Text.Json.JsonElement>>(
                "appointments/closures", authenticate_user: true, suppress_errors: true);
            string day = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (response is not null && response.TryGetValue("closures", out var list) &&
                list.ValueKind == System.Text.Json.JsonValueKind.Object && list.TryGetProperty(day, out var reason) &&
                reason.ValueKind == System.Text.Json.JsonValueKind.String)
                message = reason.GetString()!;
        }
#endif
        await Shell.Current.DisplayAlert("Unavailable Date", message, "OK");
    }

    public async Task LoadBookmarks() // For when the user is looking at their personal calendar
    {

        List<BookMark> bookmarks = await calendarService.GetBookmarksByUser(cloudService.currentUser?.Uid);

        foreach (var bookmark in bookmarks)
        {

            if (!Events.ContainsKey(ExtraFuncs.FromUnixTimestamp(bookmark.StartTime)))
            {
                Events[ExtraFuncs.FromUnixTimestamp(bookmark.StartTime)] = new List<BookMark>();
            }
            ((List<BookMark>)Events[ExtraFuncs.FromUnixTimestamp(bookmark.StartTime)]).Add(bookmark);

        }
    }


}

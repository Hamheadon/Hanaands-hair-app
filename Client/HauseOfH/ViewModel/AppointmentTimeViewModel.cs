using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HauseOfH.Model;
using HauseOfH.Service;

namespace HauseOfH.ViewModel;

public partial class AppointmentTimeViewModel : BaseVM, IQueryAttributable
{
    private DateTime selectedDate;

    [ObservableProperty]
    public TimeSpan selectedTime;

 

    [ObservableProperty]
    public string timeSlotNote;

   
    private HairDo RelayedHairDo;

    public ObservableCollection<AvailabilitySlot> AppointmentsOnSelectedDate { get; } = new();
    private bool availabilityReady;

    public ICommand ConfirmTimeCommand => new AsyncRelayCommand(ReturnToPreviousPage);
    public AppointmentTimeViewModel(CloudService cloudService) : base(cloudService)
    {
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("SelectedDate", out var selectedDateObj) && selectedDateObj is DateTime selectedDate)
        {
            this.selectedDate = selectedDate;
            try
            {
                await FetchAppointmentsForSelectedDate();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error loading availability: {ex}");
                await Shell.Current.DisplayAlert("Error", "Unable to load availability. Please return and try again.", "OK");
            }
        }
        if (query.TryGetValue("HairDo", out var hairDoObj) && hairDoObj is HairDo hairDo)
        {
            RelayedHairDo = hairDo;
            // Hair do duration is in minutes
            var hours = hairDo.Duration / 60;
            var minutes = hairDo.Duration % 60;
            TimeSlotNote = $"You have selected {hairDo.Name} which takes {hours} hours and {minutes} minutes.";
        }
    }

    public async Task ReturnToPreviousPage()
    {
        try
        {
            if (!availabilityReady)
            {
                await Shell.Current.DisplayAlert("Error", "Availability has not been loaded. Please return and try again.", "OK");
                return;
            }
            selectedDate = new DateTime(selectedDate.Year, selectedDate.Month, selectedDate.Day, 0, 0, 0); // Ensure the date is at the start of the day
            Debug.WriteLine($"Selected Time: {SelectedTime}");
            if (SelectedTime == TimeSpan.Zero)
            {
                await Shell.Current.DisplayAlert("Error", "Please select a time before continuing.", "OK");
                return;
            }
            bool overlaps = false;
            // Check if the selected time overlaps with any existing appointments
            selectedDate = selectedDate.AddHours(SelectedTime.Hours).AddMinutes(SelectedTime.Minutes); // Combine date and time
            long selectedStartTime = BusinessTime.ToUnixSeconds(selectedDate);
            long selectedEndTime = selectedStartTime + (RelayedHairDo.Duration * 60); // Duration is in minutes, convert to seconds
            foreach (var appointment in AppointmentsOnSelectedDate)
            {
                long appointmentStartTime = appointment.Start;
                long appointmentEndTime = appointment.End;
                if ((selectedStartTime < appointmentEndTime && selectedEndTime > appointmentStartTime) ||
                    (selectedStartTime >= appointmentStartTime && selectedStartTime < appointmentEndTime) ||
                    (selectedEndTime > appointmentStartTime && selectedEndTime <= appointmentEndTime))
                {
                    overlaps = true;
                    break;
                }
            }
            if (overlaps)
            {
                await Shell.Current.DisplayAlert("Error", "The selected time overlaps with an existing appointment. Please choose a different time.", "OK");
                return;
            }

            var returnQuery = new Dictionary<string, object>
            {
                { "SelectedTime", selectedDate },
            };



            await Shell.Current.GoToAsync("..", true, returnQuery);
        }
        catch (ArgumentException)
        {
            await Shell.Current.DisplayAlert("Invalid time",
                "This London time is skipped or occurs twice because the clocks change. Please choose another time.", "OK");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error returning to previous page: {ex.Message}");
            Debug.WriteLine(ex.StackTrace);
            await Shell.Current.DisplayAlert("Error", "Failed to confirm the time. Please try again.", "OK");
        }
    }

    public async Task FetchAppointmentsForSelectedDate()
    {
        availabilityReady = false;
        AppointmentsOnSelectedDate.Clear();
        DateTime day = selectedDate.Date;
#if BOOKING_SANDBOX
        var result = await BookingSandboxSession.ReadAvailabilityAsync(day);
#else
        long start = BusinessTime.ToUnixSeconds(day);
        long end = BusinessTime.ToUnixSeconds(day.AddDays(1));
        var result = await FirebaseService.DoAutoHTTPRequest<AvailabilityResponse>(
            $"appointments/availability?start={start}&end={end}", authenticate_user: true);
#endif
        if (result?.Slots is null || result.Slots.Any(slot => slot.Start < 0 || slot.End <= slot.Start))
            throw new InvalidOperationException("The availability response was invalid.");
        if (selectedDate.Date != day)
            return;
        foreach (var slot in result.Slots)
            AppointmentsOnSelectedDate.Add(slot);
        availabilityReady = true;
    }


}

public sealed class AvailabilityResponse
{
#if BOOKING_SANDBOX
    [JsonPropertyName("blocked_dates")]
    public List<long>? BlockedDates { get; set; }
#endif
    [JsonPropertyName("slots")]
    public List<AvailabilitySlot>? Slots { get; set; }
}

public sealed class AvailabilitySlot
{
    [JsonPropertyName("start")]
    public long Start { get; set; }

    [JsonPropertyName("end")]
    public long End { get; set; }

    [JsonIgnore]
    public string Timespan => $"{ExtraFuncs.FromUnixTimestamp(Start):HH:mm} - {ExtraFuncs.FromUnixTimestamp(End):HH:mm}";
}

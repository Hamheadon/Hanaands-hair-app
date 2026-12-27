using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Firebase.Database.Query;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.Views;
using HauseOfH.Controls;
using System.Text.Json;
using Firebase.Storage;

namespace HauseOfH.ViewModel;

public partial class AppointmentViewModel : BaseVM, IQueryAttributable
{
    public Appointment _appointment {get; private set;}

    private readonly ICalendarService calendarService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndTime))]
    [NotifyPropertyChangedFor(nameof(Timespan))]

    public DateTime focusDate = BusinessTime.Today;


    [ObservableProperty]
    public string customerName;

    private string _id;

    [ObservableProperty]
    public string description;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndTime))]
    [NotifyPropertyChangedFor(nameof(Timespan))]
    public HairDo targetHairDo;

    [ObservableProperty]
    public bool dateSelected = false;

    [ObservableProperty]
    public string userProfileImage;

    [ObservableProperty]
    public bool refundRequested = false;

    [ObservableProperty]
    public bool userProfileImageLoaded = false;

    [ObservableProperty]
    public string hairDoImage;

    [ObservableProperty]
    public bool hasReceipt = false;

    [ObservableProperty]
    public string receiptUrl;

    [ObservableProperty]
    public float pricePaid;

    public long EndTime => TargetHairDo != null ? _appointment.StartTime + (TargetHairDo.Duration * 60) : 0;

    public string Timespan => $"{ExtraFuncs.FromUnixTimestamp(_appointment.StartTime):HH:mm} - {ExtraFuncs.FromUnixTimestamp(EndTime):HH:mm}";

    public ObservableCollection<HairDo> AvailableHairDos { get; } = new ObservableCollection<HairDo>();

    public ICommand SelectDateCommand => new AsyncRelayCommand(OpenCalendarForSelection);
    public ICommand ConfirmAppointmentCommand => new AsyncRelayCommand(ConfirmAppointment);

    public ICommand RequestRefundCommand => new AsyncRelayCommand(TakeRefundAction);

    public ICommand ChooseHairDoCommand => new AsyncRelayCommand(async () =>
    {
        await Shell.Current.GoToAsync(nameof(HairDosPage), true);
    });

    public ICommand ViewReceiptCommand => new AsyncRelayCommand(async () =>
    {
        if (string.IsNullOrEmpty(ReceiptUrl))
        {
            await Shell.Current.DisplayAlert("Error", "No receipt available for this appointment.", "OK");
            return;
        }
        await Browser.OpenAsync(ReceiptUrl, BrowserLaunchMode.SystemPreferred);
    });

    public AppointmentViewModel(Appointment appointment, CloudService cloudService, bool init_immediately=true) : base(cloudService)
    {
        _appointment = appointment;
        this.cloudService = cloudService;
        if (init_immediately)
        {
            DoAsyncInit();
        }
    }
public AppointmentViewModel(string appointmentId, CloudService cloudService) : base(cloudService)
    {
        _id = appointmentId;
        this.cloudService = cloudService;
        DoAsyncInit();
    }

    public AppointmentViewModel(CloudService cloudService, ICalendarService calendarService) : base(cloudService)
    {
        this.calendarService = calendarService;
#if BOOKING_SANDBOX
        TargetHairDo = BookingSandboxSession.SampleHairDo();
        long pendingStart = Preferences.Default.Get($"sandbox.pending.{BookingSandboxSession.CustomerId}", 0L);
        if (pendingStart > 0)
        {
            FocusDate = BusinessTime.FromUnixSeconds(pendingStart);
            DateSelected = true;
        }
#endif
    }

    public async Task DoAsyncInit()
    {
        if (_appointment == null)
        {
            await LoadAppointment();
        }
        await FetchHairDo();
        BookMark bookmark = await FirebaseService.instance_db().Child("Bookmarks").Child(cloudService.currentUser.Uid)
            .Child(_appointment.BookmarkID)
            .OnceSingleAsync<BookMark>();
        if (bookmark != null)
            Description = bookmark.Description;
        FocusDate = ExtraFuncs.FromUnixTimestamp(_appointment.StartTime);
        PricePaid = _appointment.PricePaid;
        await FetchUserProfileImage();
    }

    internal void SetListSummary(HairDo? hairDo)
    {
        TargetHairDo = hairDo ?? new HairDo { Name = "Salon appointment" };
        FocusDate = ExtraFuncs.FromUnixTimestamp(_appointment.StartTime);
        PricePaid = _appointment.PricePaid;
    }

    public async Task LoadAppointment()
    {
        _appointment = await FirebaseService.getInstance().db_client
            .Child("Appointments")
            .Child(_id)
            .OnceSingleAsync<Appointment>();
       
    }

    public async Task LoadReceipts()
    {
        string _receiptUrl = await FirebaseService.getInstance().db_client
               .Child("appointment_receipts")
               .Child(_appointment.ID)
               .OnceSingleAsync<string>();
        if (!string.IsNullOrEmpty(_receiptUrl))
        {
            ReceiptUrl = _receiptUrl;
            HasReceipt = true;
        }
        else
        {
            HasReceipt = false;
            ReceiptUrl = string.Empty;
        }
    }
    public async Task GetUserImage()
    {
        string downloadedImage = await cloudService.FetchUserProfileImage(_appointment.CustomerID);
        if (downloadedImage != null)
        {
            UserProfileImage = downloadedImage;
            UserProfileImageLoaded = true;
        }
        else
        {
            UserProfileImageLoaded = false;
        }
    }

    public async Task LoadFullDetails()
    {
        await DoAsyncInit();
        await LoadReceipts();
        string customer_name = await FirebaseService.getInstance().db_client
            .Child("users")
            .Child(_appointment.CustomerID)
            .Child("Username")
            .OnceSingleAsync<string>();
        CustomerName = customer_name ?? "Unknown User";
        HairDoViewModel vm = new HairDoViewModel(TargetHairDo, cloudService, setup_immediately: false);
        HairDoImage = await vm.GetHairDoImage();
        await GetUserImage();
    }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        try
        {
            
            if (query.ContainsKey("LoadDetails"))
            {
                _appointment = (Appointment)query["Appointment"];
                await LoadFullDetails();
                query.Clear();
                return;
            }
            else if (query.ContainsKey("selectedHairDoVM") && query["selectedHairDoVM"] is HairDoViewModel selectedHairDoVM)
            {
                TargetHairDo = selectedHairDoVM.hairDo;
                HairDoImage = selectedHairDoVM.HairDoImage;
                DoSetUps();
            }
            else if (query.TryGetValue("Appointment", out var appointmentObj) && appointmentObj is Appointment appointment)
            {
                _appointment = appointment;
                FetchHairDo();
            }
            else if (query.ContainsKey("AppointmentID") && query["AppointmentID"] is not null)
            {
                string appointmentId = query["AppointmentID"].ToString();
                Debug.WriteLine($"Fetching appointment with ID: {appointmentId}");
                _id = appointmentId;
                await LoadFullDetails();
            }

            else if (query.ContainsKey("fetchHairDos"))
            {
                Debug.WriteLine("Fetching hairdos from Firebase");
                Dictionary<string, HairDo> hairDos = await FirebaseService.getInstance().db_client
                    .Child("HairDos")
                    .OnceSingleAsync<Dictionary<string, HairDo>>();
                if (hairDos != null)
                {
                    AvailableHairDos.Clear();
                    foreach (var hairDo in hairDos)
                    {
                        Debug.WriteLine($"Fetched hairdo: {hairDo.Value.Name}");
                        AvailableHairDos.Add(hairDo.Value);
                    }
                }

                // webSocketService.MessageReceived += OnMessageReceived;

            }
            else if (query.TryGetValue("SelectedHairDo", out var selectedHairDoObj) && selectedHairDoObj is HairDo selectedHairDo)
            {
                TargetHairDo = selectedHairDo;
            }
            else if (query.TryGetValue("SelectedHairDoID", out var selectedHairDoIdObj) && selectedHairDoIdObj is string selectedHairDoId)
            {
                HairDo CloudHairDo = await FirebaseService.getInstance().db_client
                    .Child("HairDos")
                    .Child(selectedHairDoId)
                    .OnceSingleAsync<HairDo>();
                if (CloudHairDo != null)
                {
                    TargetHairDo = CloudHairDo;
                }
                else
                {
                    TargetHairDo = new HairDo
                    {
                        Name = "Unknown",
                        Description = "No description available"
                    };
                }
            }
            if (query.TryGetValue("SelectedDate", out var selectedDateObj) && selectedDateObj is DateTime selectedDate)
            {
                FocusDate = selectedDate;
                DateSelected = true;
            }
            query.Clear(); // Clear the query after processing to avoid reprocessing
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error applying query attributes: {ex.Message}");
            Debug.WriteLine(ex.StackTrace);
            await Shell.Current.DisplayAlert("Error", "Failed to load appointment details. Please try again.", "OK");
        }
    }

    public async Task TakeRefundAction()
    {
        if (cloudService.isAdmin)
        {
            await RefundUser();
        }
        else
        {
            bool confirmation = await Shell.Current.DisplayAlert("Confirm Refund",
                "Are you sure you want to request a refund for this appointment?", "Yes", "No");
            if (!confirmation)
                return;
            Dictionary<string, string>? response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, string>>($"appointments/request_refund/{_appointment.ID ?? _id}", authenticate_user: true, is_post: true);
            if (response == null)
            {
                await Shell.Current.DisplayAlert("Error", "Failed to request the refund. Please try again.", "OK");
                return;
            }

            if (response.TryGetValue("error", out string? error))
            {
                await Shell.Current.DisplayAlert("Error", error, "OK");
                return;
            }
            if (!response.TryGetValue("message", out string? message) || string.IsNullOrWhiteSpace(message))
            {
                await Shell.Current.DisplayAlert("Error", "The refund request response was invalid. Please try again.", "OK");
                return;
            }
            RefundRequested = true;
            await Shell.Current.DisplayAlert("Success", message, "OK");
        }
    }

    public async Task RefundUser()
    {
        bool confirmation = await Shell.Current.DisplayAlert("Confirm Refund",
            "Are you sure you want to refund the user for this appointment?", "Yes", "No");
        if (!confirmation)
            return;
        Dictionary<string, string>? response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, string>>($"appointments/issue_refund/{_appointment.ID}", new Dictionary<string, object>
        {
            {"appointment_id", _appointment.ID },
            {"customer_id", _appointment.CustomerID }
        }, authenticate_user: true, is_post: true);
        if (response == null)
        {
            await Shell.Current.DisplayAlert("Error", "Failed to process the refund. Please try again.", "OK");
            return;
        }

        if (response.TryGetValue("error", out string? error))
        {
            await Shell.Current.DisplayAlert("Error", error, "OK");
            return;
        }
        await Shell.Current.DisplayAlert("Success", response["message"], "OK");
        AppointmentsPage.NewAppointmentCreated = true; // Notify the appointments page to refresh
        await Shell.Current.GoToAsync("..");
    }


    public async Task ConfirmAppointment()
    {
        try
        {
            if (TargetHairDo == null)
            {
                await Shell.Current.DisplayAlert("Error", "Please select a hairdo before confirming the appointment.", "OK");
                return;
            }

            if (FocusDate == default || !DateSelected)
            {
                await Shell.Current.DisplayAlert("Error", "Please select a date and time for the appointment.", "OK");
                return;
            }
            if (_appointment == null)
            {
                _appointment = new Appointment();
            }
            _appointment.StartTime = BusinessTime.ToUnixSeconds(FocusDate);
            _appointment.EndTime = _appointment.StartTime + (TargetHairDo.Duration * 60);
            _appointment.HairDoID = TargetHairDo.ID;
#if BOOKING_SANDBOX
            _appointment.CustomerID = BookingSandboxSession.CustomerId;
            string pendingKey = $"sandbox.pending.{_appointment.CustomerID}";
#else
            _appointment.CustomerID = cloudService.currentUser.Uid;
#endif

            string draftKey = $"hauseofh.booking.{_appointment.CustomerID}.{_appointment.HairDoID}.{_appointment.StartTime}";
            string requestId = Preferences.Default.Get(draftKey, string.Empty);
            if (string.IsNullOrEmpty(requestId))
            {
                requestId = Guid.NewGuid().ToString();
                Preferences.Default.Set(draftKey, requestId);
            }
#if BOOKING_SANDBOX
            Preferences.Default.Set(pendingKey, _appointment.StartTime);
            Dictionary<string, string>? response = await BookingSandboxSession.CheckoutAsync(_appointment, requestId);
#else
            Dictionary<string, string>? response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, string>>("appointments/", new Dictionary<string, object>
       {
           {"appointment", _appointment},
           {"request_id", requestId}
       }, authenticate_user: true, is_post: true);
#endif
            if (response == null)
            {
                await Shell.Current.DisplayAlert("Error", "Failed to confirm the appointment. Please try again.", "OK");
                return;
            }

            if (response.TryGetValue("error", out string? error))
            {
                await Shell.Current.DisplayAlert("Error", error, "OK");
                return;
            }
            if (response.TryGetValue("status", out string? status))
            {
                if (status == "confirmed")
                {
                    Preferences.Default.Remove(draftKey);
#if BOOKING_SANDBOX
                    Preferences.Default.Remove(pendingKey);
                    DateSelected = false;
                    await Shell.Current.DisplayAlert("Sandbox booking", "Your test booking is confirmed. No real payment was taken.", "OK");
#else
                    AppointmentsPage.NewAppointmentCreated = true;
                    await Shell.Current.DisplayAlert("Booking", "Your booking is confirmed.", "OK");
                    await Shell.Current.GoToAsync("..");
#endif
                    return;
                }
                if (status == "released")
                {
                    Preferences.Default.Remove(draftKey);
#if BOOKING_SANDBOX
                    Preferences.Default.Remove(pendingKey);
#endif
                    await Shell.Current.DisplayAlert("Booking", "This checkout has ended. Select Confirm again to start a new one.", "OK");
                    return;
                }
                if (status == "processing")
                {
                    await Shell.Current.DisplayAlert("Booking", "Stripe has not confirmed your booking yet. Check Appointments before trying again.", "OK");
                    return;
                }
            }
            if (!response.TryGetValue("url", out string? checkoutUrl)
                || !Uri.TryCreate(checkoutUrl, UriKind.Absolute, out var checkoutUri)
                || checkoutUri.Scheme != Uri.UriSchemeHttps || checkoutUri.Host != "checkout.stripe.com")
            {
                await Shell.Current.DisplayAlert("Booking", "No valid Stripe checkout link was returned. Please try again.", "OK");
                return;
            }
            await Browser.OpenAsync(checkoutUri, BrowserLaunchMode.SystemPreferred);
            //     await Shell.Current.Navigation.PushAsync(new CustomWebView(response["url"], onRedirectActions: new Dictionary<string, Action>
            // {
            //     { "https://www.google.com", () =>{
            //         // Handle redirect to Google
            //         calendarService.AddBookMarksToCalendar();
            //         AppointmentsPage.NewAppointmentCreated = true;
            //         Shell.Current.GoToAsync("..");
            //     } }
            // }));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error confirming appointment: {ex.Message}");
            Debug.WriteLine(ex.StackTrace);
            await Shell.Current.DisplayAlert("Error", "Failed to confirm the appointment. Please try again.", "OK");
        }
    }

    public async Task CheckForNewAppointment()
    {
        Dictionary<string, object>? response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, object>>("/appointments/last_created", authenticate_user: true, is_post: false);
        if (response == null)
        {
            Debug.WriteLine("No new appointment found.");
            return;
        }
        if (response.TryGetValue("appointment", out var appointmentObj) && appointmentObj is Appointment appointment)
        {
            if (_appointment != null && _appointment.ID == appointment.ID)
            {
                Debug.WriteLine("No new appointment found, already have the latest.");
                return;
            }
            // If we have a new appointment, update the view model
            Debug.WriteLine($"New appointment found: {appointment.ID}");
            await calendarService.AddBookMarksToCalendar();
            AppointmentsPage.NewAppointmentCreated = true;
            await Shell.Current.GoToAsync("..");
        }
        else if (response.TryGetValue("error", out var errorObj) && errorObj is string error)
        {
            Debug.WriteLine($"Error fetching new appointment: {error}");
            await Shell.Current.DisplayAlert("Error", error, "OK");
            return;
        }

    }

    public async Task OpenCalendarForSelection()
    {
        if (TargetHairDo == null)
        {
            await Shell.Current.DisplayAlert("Error", "Please select a hairdo before selecting a date and time.", "OK");
            return;
        }
        await Shell.Current.GoToAsync(nameof(CalendarPage), true, new Dictionary<string, object>
        {
            {"Description", "Select a date and time for the appointment." },
            { "ReturningDate", true }, {"ReturningTime", true }, {"HairDo", TargetHairDo }
        });
    }

    private async Task FetchHairDo()
    {
        HairDo CloudHairDo = await FirebaseService.getInstance().db_client
            .Child("HairDos")
            .Child(_appointment.HairDoID)
            .OnceSingleAsync<HairDo>();
        if (CloudHairDo != null)
        {
            TargetHairDo = CloudHairDo;
        }
        else
        {
            TargetHairDo = new HairDo
            {
                Name = "Unknown",
                Description = "No description available"
            };
        }
    }
    public async Task FetchUserProfileImage(bool forceRefresh = false)
    {
        string? path = await cloudService.FetchUserProfileImage(_appointment.CustomerID, forceRefresh);
        UserProfileImageLoaded = !string.IsNullOrEmpty(path);
        UserProfileImage = path ?? "pfp.png";
    }
}

using System.Collections.ObjectModel;
using System.Diagnostics;
using Firebase.Database.Query;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

namespace HauseOfH.Views;

public partial class AppointmentsPage : ContentPage, ITopLevelPage
{
	private enum AppointmentList { Upcoming, Past, Refunds }

	private readonly CloudService cloudService;
	private readonly ICalendarService calendarService;
	private AppointmentList currentList;
	private bool loaded;

	public static bool NewAppointmentCreated { get; set; }
	public static AppointmentsPage? CurrentInstance { get; private set; }
	public ObservableCollection<AppointmentViewModel> Appointments { get; } = new();
	public string EmptyMessage { get; private set; } = "No upcoming appointments.";

	public AppointmentsPage(CloudService cloudService, ICalendarService calendarService)
	{
		InitializeComponent();
		this.cloudService = cloudService;
		this.calendarService = calendarService;
		BindingContext = this;
		CurrentInstance = this;
	}

	public void DoLogOutCleanUp()
	{
		loaded = false;
		currentList = AppointmentList.Upcoming;
		Appointments.Clear();
		UpdateListHeading();
		Navigation.PopToRootAsync();
	}

	private bool CanViewAppointments => cloudService.loggedIn &&
		cloudService.authToken is { Type: not TokenType.Improvised } &&
		cloudService.currentUser?.Uid is { Length: > 0 };

	private async Task LoadAppointments(AppointmentList list)
	{
		if (IsBusy || !CanViewAppointments || (list == AppointmentList.Refunds && !cloudService.isAdmin))
			return;
		IsBusy = true;
		var session = cloudService.authToken;
		var userId = cloudService.currentUser.Uid;
		bool admin = cloudService.isAdmin;
		try
		{
			var db = FirebaseService.instance_db();
			var node = db.Child("Appointments");
			var appointments = new List<Appointment>();
			if (list == AppointmentList.Refunds)
			{
				var ids = await db.Child("refund_requests").OnceSingleAsync<List<string>>();
				foreach (string id in (ids ?? []).Distinct(StringComparer.Ordinal))
				{
					var appointment = await node.Child(id).OnceSingleAsync<Appointment>();
					if (appointment is null)
					{
						Debug.WriteLine("Refund request references a missing appointment.");
						continue;
					}
					appointment.ID = id;
					appointments.Add(appointment);
				}
			}
			else
			{
				long today = ExtraFuncs.todaysStamp(true);
				var result = admin
					? await (list == AppointmentList.Past
						? node.OrderBy("StartTime").EndAt(today - 1)
						: node.OrderBy("StartTime").StartAt(today))
						.OnceSingleAsync<Dictionary<string, Appointment>>()
					: await node.OrderBy("CustomerID").EqualTo(userId).OnceSingleAsync<Dictionary<string, Appointment>>();
				foreach (var (id, appointment) in result ?? [])
				{
					if ((appointment.StartTime < today) != (list == AppointmentList.Past))
						continue;
					appointment.ID = id;
					appointments.Add(appointment);
				}
			}

			if (!ReferenceEquals(session, cloudService.authToken) || !CanViewAppointments || admin != cloudService.isAdmin)
				return;
			var ordered = list == AppointmentList.Past
				? appointments.OrderByDescending(item => item.StartTime)
				: appointments.OrderBy(item => item.StartTime);
			var catalogue = appointments.Count == 0 ? null :
				await db.Child("HairDos").OnceSingleAsync<Dictionary<string, HairDo>>();
			if (!ReferenceEquals(session, cloudService.authToken) || !CanViewAppointments || admin != cloudService.isAdmin)
				return;
			var rows = ordered.Select(item =>
			{
				var row = new AppointmentViewModel(item, cloudService, init_immediately: false);
				row.SetListSummary(item.HairDoID is { Length: > 0 } id ? catalogue?.GetValueOrDefault(id) : null);
				return row;
			}).ToList();
			currentList = list;
			UpdateListHeading();
			Appointments.Clear();
			foreach (var row in rows)
				Appointments.Add(row);
			loaded = true;
#if IOS || ANDROID
			if (list == AppointmentList.Upcoming && !admin)
			{
				try
				{
					await AppointmentReminders.SyncAsync(appointments, () =>
						ReferenceEquals(session, cloudService.authToken) && CanViewAppointments && !cloudService.isAdmin);
				}
				catch (Exception ex)
				{
					Debug.WriteLine($"Unable to update appointment reminders: {ex.GetType().Name}");
					await DisplayAlertAsync("Reminders", "Appointments loaded, but reminders could not be updated. Pull to refresh to retry.", "OK");
				}
			}
#endif
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to load appointments: {ex.GetType().Name}");
			await DisplayAlertAsync("Appointments", "Unable to load this list. Pull to refresh or try the filter again.", "OK");
		}
		finally
		{
			IsBusy = false;
		}
	}

	private void UpdateListHeading()
	{
		ListHeading.Text = currentList switch
		{
			AppointmentList.Past => "Past appointments",
			AppointmentList.Refunds => "Refund requests",
			_ => "Upcoming appointments"
		};
		EmptyMessage = AppointmentEmptyMessage.Format(currentList switch
		{
			AppointmentList.Past => AppointmentEmptyKind.Past,
			AppointmentList.Refunds => AppointmentEmptyKind.Refunds,
			_ => AppointmentEmptyKind.Upcoming
		}, cloudService.currentUser?.Username, CanViewAppointments);
		ImportCalendarButton.IsVisible = CanViewAppointments && currentList == AppointmentList.Upcoming;
		OnPropertyChanged(nameof(EmptyMessage));
	}

	private async void OpenAppointment(object sender, SelectionChangedEventArgs e)
	{
		if (e.CurrentSelection.FirstOrDefault() is not AppointmentViewModel appointment || !CanViewAppointments)
			return;
		appointmentsCollectionView.SelectedItem = null;
		try
		{
			await Shell.Current.GoToAsync(nameof(AppointmentDetails), new ShellNavigationQueryParameters
			{
				["LoadDetails"] = true,
				["Appointment"] = appointment._appointment
			});
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to open appointment: {ex.GetType().Name}");
			await DisplayAlertAsync("Appointments", "Unable to open this appointment. Please try again.", "OK");
		}
	}

	private async void newAppointmentButton_Clicked(object sender, EventArgs e)
	{
		if (cloudService.isAdmin)
			return;
		if (!CanViewAppointments)
		{
			await DisplayAlertAsync("Appointments", "Sign in to create an appointment.", "OK");
			return;
		}
		try
		{
			await Shell.Current.GoToAsync(nameof(NewAppointmentPage),
				new ShellNavigationQueryParameters { ["fetchHairDos"] = true });
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to open appointment form: {ex.GetType().Name}");
			await DisplayAlertAsync("Appointments", "Unable to open the appointment form. Please try again.", "OK");
		}
	}

	private async void RefreshView_Refreshing(object sender, EventArgs e)
	{
		try
		{
			await LoadAppointments(currentList);
		}
		finally
		{
			refresh_view.IsRefreshing = false;
		}
	}

	private async void ImportCalendarButton_Clicked(object sender, EventArgs e)
	{
		if (!CanViewAppointments || currentList != AppointmentList.Upcoming || !ImportCalendarButton.IsEnabled)
			return;
		var session = cloudService.authToken;
		ImportCalendarButton.IsEnabled = false;
		ImportCalendarButton.Text = "Adding bookings...";
		try
		{
			await calendarService.AddBookMarksToCalendar();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to sync calendar bookmarks: {ex.GetType().Name}");
			if (CanViewAppointments && ReferenceEquals(session, cloudService.authToken))
				await DisplayAlertAsync("Calendar", "Unable to sync calendar bookmarks. Please try again.", "OK");
		}
		finally
		{
			ImportCalendarButton.Text = "Add bookings to device calendar";
			ImportCalendarButton.IsEnabled = true;
		}
	}

	public async void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
	{
		appointmentsCollectionView.SelectedItem = null;
		RefundRequestsButton.IsVisible = cloudService.isAdmin;
		newAppointmentButton.IsVisible = !cloudService.isAdmin;
		UpdateListHeading();
		if (!loaded || NewAppointmentCreated || currentList == AppointmentList.Refunds)
		{
			NewAppointmentCreated = false;
			await LoadAppointments(currentList);
		}
	}

	private async void RefundRequestsButton_Clicked(object sender, EventArgs e) => await LoadAppointments(AppointmentList.Refunds);
	private async void PastAppointmentsButton_Clicked(object sender, EventArgs e) => await LoadAppointments(AppointmentList.Past);
	private async void AllAppointmentsButton_Clicked(object sender, EventArgs e) => await LoadAppointments(AppointmentList.Upcoming);
}

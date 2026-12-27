namespace HauseOfH.Views;

using System.Collections.ObjectModel;
using HauseOfH.ViewModel;
using HauseOfH.Service;
using System.Windows.Input;

public partial class RefundsPage : ContentPage, ITopLevelPage
{
	private readonly CloudService cloudService;
	public ObservableCollection<AppointmentViewModel> Refunds { get; } = new ObservableCollection<AppointmentViewModel>();

	public static RefundsPage CurrentInstance { get; private set; }

	public ICommand OpenRefundCommand => new Command<AppointmentViewModel>(async (refund) =>
	{
		if (refund == null)
			return;
		await Shell.Current.GoToAsync(nameof(AppointmentDetails), true, new Dictionary<string, object>
		{
			{"LoadDetails", true},
			{ "Appointment", refund._appointment}
		});
	});

	public RefundsPage(CloudService cloudService)
	{
		InitializeComponent();
		this.cloudService = cloudService;
		BindingContext = this;
		CurrentInstance = this;
	}

	public void DoLogOutCleanUp()
	{
		Refunds.Clear();
		Navigation.PopToRootAsync();
	}
	public async void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
	{
		if (cloudService == null || !cloudService.loggedIn)
		{
			return;
		}
		refundsCollectionView.SelectedItem = null; // Deselect any previously selected item
		if (cloudService.isAdmin)
		{
			LoadAppointments(false);
		}
		else
		{
			await DisplayAlert("Access Denied", "You do not have permission to view this page.", "OK");
			await Shell.Current.GoToAsync(nameof(AppointmentsPage));
		}
	}

	private async void LoadAppointments(bool forceRefresh)
	{
		// Load appointments logic here
		if (IsBusy)
			return;
		if (!forceRefresh && Refunds.Count > 0)
			return;
		IsBusy = true;
		Refunds.Clear();
		List<string> refundIDs = await FirebaseService.instance_db().Child("refund_requests").OnceSingleAsync<List<string>>();
		if (refundIDs == null || refundIDs.Count == 0)
		{
			IsBusy = false;
			return;
		}
		foreach (string refundID in refundIDs)
		{
			AppointmentViewModel vm = new AppointmentViewModel(refundID, cloudService);
			Refunds.Add(vm);
		}
	}

	private void RefreshView_Refreshing(object sender, EventArgs e)
	{
		LoadAppointments(true);
		refreshView.IsRefreshing = false;
	}
}
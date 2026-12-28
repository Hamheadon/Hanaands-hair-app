using System.Diagnostics;
using HauseOfH.Model;
using HauseOfH.Service;

namespace HauseOfH.Views;

public partial class LoadingPage : ContentPage
{

	private readonly CloudService accountCloudService;
	private readonly INotificationsService notificationsService;
	private bool startupStarted;

	public LoadingPage(CloudService cloudService, INotificationsService notificationsService)
	{
		InitializeComponent();
		this.accountCloudService = cloudService;
		this.notificationsService = notificationsService;
	}	

	
	
	private async void Shell_Appearing(object sender, EventArgs e)
	{
		if (startupStarted)
			return;
		startupStarted = true;
		var elapsed = Stopwatch.StartNew();
		try
		{
			Debug.WriteLine("AppShell Appearing");
			if (!accountCloudService.loggedIn)
			{
				await accountCloudService.loadStoredData();
				Debug.WriteLine($"Session timing: stored session read {elapsed.ElapsedMilliseconds} ms");
				if (string.IsNullOrEmpty(accountCloudService.authToken?.db_token) &&
					string.IsNullOrEmpty(accountCloudService.authToken?.firebase_refresh_token))
				{
					Debug.WriteLine("No token found, creating temporary session.");
					StartupStatusLabel.Text = "Creating a temporary session...";
					await accountCloudService.CreateImprovisedAuth();
					((AppShell)Shell.Current).HideAdminFeatures();
				}
				else
				{
					Debug.WriteLine("Token found, attempting auto sign-in.");
					StartupStatusLabel.Text = "Signing in...";
					await accountCloudService.DoAutoSignIn();
				}
			}
			else
			{
				Debug.WriteLine("User already logged in, navigating to home page.");
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to restore startup session: {ex.GetType().Name}");
			accountCloudService.loggedIn = false;
			await DisplayAlert("Error", "Unable to restore the saved session. Please check your connection and sign in again.", "OK");
		}
		try
		{
			StartupStatusLabel.Text = "Opening the app...";
			if (Navigation.ModalStack.Contains(this))
				await Navigation.PopModalAsync();
			if (!accountCloudService.loggedIn)
				await Shell.Current.GoToAsync(nameof(MainPage));
			else if (HairDosPage.CurrentInstance != null)
				HairDosPage.CurrentInstance.ContentPage_NavigatedTo(null, null);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to finish startup navigation: {ex.GetType().Name}");
			await DisplayAlert("Startup", "Unable to open sign in. Please restart the app.", "OK");
		}
		if (Shell.Current is AppShell shell)
			await shell.CompleteStartupNavigationAsync();
		Debug.WriteLine($"Session timing: startup session and navigation {elapsed.ElapsedMilliseconds} ms");
	}
}
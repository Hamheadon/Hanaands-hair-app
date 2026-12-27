namespace HauseOfH;

using System.Diagnostics;
using HauseOfH.Service;
using HauseOfH.Views;

#if ANDROID || IOS
using Plugin.Firebase.CloudMessaging;
#endif

public partial class AppShell : Shell
{
	private readonly CloudService accountCloudService;
	private readonly INotificationsService notificationsService;

	private readonly WebSocketService webSocketService;
	private bool startupStarted;

#if ANDROID || IOS
	private readonly Queue<(string Page, string? Data)> notificationRoutes = new();
	private bool notificationNavigationReady;
	private bool openingNotification;
#endif
	internal bool CanEditFeed => accountCloudService.isAdmin;


	public AppShell(CloudService cloudService, INotificationsService notificationsService, WebSocketService webSocketService)
	{
		InitializeComponent();
		accountCloudService = cloudService;
		this.notificationsService = notificationsService;
		this.webSocketService = webSocketService;
		BindingContext = this;
		//DisableVisibility();
		Routing.RegisterRoute(nameof(HairDoDetailsPage), typeof(HairDoDetailsPage));
		Routing.RegisterRoute(nameof(NewHairDoPage), typeof(NewHairDoPage));
		Routing.RegisterRoute(nameof(CalendarPage), typeof(CalendarPage));
		Routing.RegisterRoute(nameof(NewAppointmentPage), typeof(NewAppointmentPage));
		Routing.RegisterRoute(nameof(TimeSlotPage), typeof(TimeSlotPage));
		Routing.RegisterRoute(nameof(AppointmentDetails), typeof(AppointmentDetails));
		Routing.RegisterRoute(nameof(ChatPage), typeof(ChatPage));
		Routing.RegisterRoute(nameof(NestedSettingsPage), typeof(NestedSettingsPage));
		Routing.RegisterRoute(nameof(UsersPage), typeof(UsersPage));
		Routing.RegisterRoute(nameof(MainPage), typeof(MainPage));
		Routing.RegisterRoute(nameof(ChatsPage), typeof(ChatsPage));
		Routing.RegisterRoute(nameof(NewUserPage), typeof(NewUserPage));
		Routing.RegisterRoute(nameof(HairDosPage), typeof(HairDosPage));
#if ANDROID || IOS
		CrossFirebaseCloudMessaging.Current.NotificationTapped += (sender, e) =>
		{
			if (e.Notification.Data is not { } data || !data.TryGetValue("page", out var page))
				return;
			data.TryGetValue("pageData", out var pageData);
			if (page?.ToString() is { } route)
				MainThread.BeginInvokeOnMainThread(async () =>
				{
					notificationRoutes.Enqueue((route, pageData?.ToString()));
					await OpenQueuedNotificationsAsync();
				});
		};
#endif
	}

	internal async Task CompleteStartupNavigationAsync()
	{
#if ANDROID || IOS
		notificationNavigationReady = true;
		UpdateForegroundNotificationHooks();
		await OpenQueuedNotificationsAsync();
#else
		await Task.CompletedTask;
#endif
	}

#if ANDROID || IOS
	private async Task OpenQueuedNotificationsAsync()
	{
		if (!notificationNavigationReady || openingNotification)
			return;
		openingNotification = true;
		try
		{
			while (notificationRoutes.TryDequeue(out var notification))
			{
				try
				{
					var destination = NotificationDestination.Parse(notification.Page, notification.Data);
					if (destination is null)
						continue;
					if (destination.Parameter is null)
					{
						await GoToAsync(destination.Route);
						continue;
					}
					if (!accountCloudService.loggedIn)
					{
						await DisplayAlert("Notification", "Sign in to open this notification.", "OK");
						continue;
					}
					await Navigation.PopToRootAsync();
					await GoToAsync(destination.Route, new ShellNavigationQueryParameters { [destination.Parameter] = destination.Id! });
				}
				catch (Exception ex)
				{
					Debug.WriteLine($"Unable to open notification: {ex.GetType().Name}");
					await DisplayAlert("Notification", "Unable to open this notification. You can open the relevant tab instead.", "OK");
				}
			}
		}
		finally
		{
			openingNotification = false;
		}
	}
#endif
	
	public void EnableVisibility()
	{
		IsEnabled = true;
		MainTabBar.IsVisible = true;
	}
	public void DisableVisibility()
	{
		IsEnabled = false;
		MainTabBar.IsVisible = false;
	}

	public void ShowAuthenticatedFeatures()
	{
		// AuthTab.IsVisible = false;
	}
	public void ShowUnauthenticatedFeatures()
	{
		// AuthTab.IsVisible = true;
	}

	public async void HideAdminFeatures() => await ResetChatNavigationAsync();

	protected override void OnNavigating(ShellNavigatingEventArgs args)
	{
		try
		{
			base.OnNavigating(args);

			if (args.Source == ShellNavigationSource.ShellSectionChanged)
			{
				// Check if we're switching to the same tab that's already selected
				if (args.Target.Location.OriginalString == CurrentItem.CurrentItem.CurrentItem?.Route && CurrentItem.CurrentItem.CurrentItem == ChatsTab
				&& !accountCloudService.isAdmin)
				{
					// Cancel the navigation to prevent reloading the same page
					Debug.WriteLine("Cancelling navigation to the same ChatsPage tab.");
					args.Cancel(); // Prevent the navigation
				}
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Error in OnNavigating: {ex.Message}");
			Debug.WriteLine($"Stack Trace: {ex.StackTrace}");
		}
	}

	public async void ShowAdminFeatures() => await ResetChatNavigationAsync();

	private async Task ResetChatNavigationAsync()
	{
		try
		{
			if (ChatGateWayPage.CurrentInstance is { } gateway)
				await gateway.ResetAsync();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to reset chat navigation: {ex}");
			await DisplayAlert("Chat", "Unable to reset chat. Please reopen the chat tab.", "OK");
		}
	}
	public async Task NavigateToHairDosTab()
	{
		await HairDosTab.Navigation.PopToRootAsync();
		Debug.WriteLine("Popped to root in HairDosTab");
		MainTabBar.CurrentItem = HairDosTab;

	}


	private async void Shell_Appearing(object sender, EventArgs e)
	{
		if (startupStarted)
			return;
		startupStarted = true;
		try
		{
			if (accountCloudService.loggedIn)
			{
				await CompleteStartupNavigationAsync();
				return;
			}
			await Navigation.PushModalAsync(new LoadingPage(accountCloudService, notificationsService), false);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to open startup screen: {ex.GetType().Name}");
			await DisplayAlert("Startup", "Unable to open the startup screen. Please restart the app.", "OK");
		}
	}
}
 
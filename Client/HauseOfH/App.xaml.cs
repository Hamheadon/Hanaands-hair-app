using System.Diagnostics;
using HauseOfH.Service;
namespace HauseOfH;

public partial class App : Application
{
	private readonly CloudService _accountCloudService;

	private readonly INotificationsService _notificationsService;

	private readonly WebSocketService _webSocketService;

	private readonly string[] directories = { "HairDos", "profilePics" };
		public App(CloudService accountCloudService, INotificationsService notificationsService, WebSocketService webSocketService)
		{
		InitializeComponent();
		_accountCloudService = accountCloudService;
		_notificationsService = notificationsService;
		_webSocketService = webSocketService;
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
#if DELETION_SANDBOX
		return new Window(new Views.DeletionSandboxPage());
#elif BOOKING_SANDBOX
		return new Window(new Views.BookingSandboxShell());
#else
		var shell = new AppShell(_accountCloudService, _notificationsService, _webSocketService);
		var window = new Window(shell);
#if IOS || ANDROID
		window.Activated += (_, _) => shell.SetNotificationForeground(true);
		window.Deactivated += (_, _) => shell.SetNotificationForeground(false);
		window.Stopped += (_, _) => shell.SetNotificationForeground(false);
		window.Destroying += (_, _) => shell.DisposeForegroundNotifications();
#endif
		return window;
#endif
	}



	protected override async void OnStart()
	{
		base.OnStart(); 
		ClearGarbage();
		foreach (string dir in directories)
		{
			string path = Path.Combine(FileSystem.AppDataDirectory, dir);
			if (!Directory.Exists(path))
			{
				Directory.CreateDirectory(path);
			}
		}

	}
	protected override async void OnResume()
	{
		base.OnResume();
		Debug.WriteLine("App is resuming");
		if (!_accountCloudService.loggedIn)
			return;
		
		if (!_webSocketService.IsConnected)
		{
			await _accountCloudService.InitialiseSocket();
		}
	}
	private async Task SaveApplicationState()
	{
		// Your code to save the application state
		if (_accountCloudService.loggedIn)
			await _accountCloudService.saveData();
	}
	protected override async void OnSleep()
	{
		try
		{
			await SaveApplicationState();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to save application state: {ex.GetType().Name}");
		}
		try
		{
			await _webSocketService.DisconnectAsync();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to disconnect chat: {ex.GetType().Name}");
		}
		//ClearGarbage();
		//CleanUp();
		Debug.WriteLine("App is stopping");
	}


	private void ClearGarbage()
	{
		// if (Directory.Exists("user_data.json"))
		// {
		//     Directory.Delete("user_data.json", true);
		// }

		foreach (string dir in directories)
		{
			string path = Path.Combine(FileSystem.AppDataDirectory, dir);
			if (Directory.Exists(path))
			{
				Directory.Delete(path, true);
			}

		}
	}
}

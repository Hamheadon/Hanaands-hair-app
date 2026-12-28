using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using HauseOfH.Model;
using HauseOfH.Service;

namespace HauseOfH.Views;

public partial class NestedSettingsPage : ContentPage
{

	private readonly CloudService cloudService;
	private readonly Border businessInfoBorderRef;

	private readonly INotificationsService notificationsService;

	private readonly WebSocketService socketService;	

	public static NestedSettingsPage CurrentInstance { get; private set; }

	private double _businessInfoBorderHeight = 0;

	public NestedSettingsPage(CloudService cloudService, INotificationsService notificationsService, WebSocketService socketService)
	{
		InitializeComponent();
		this.cloudService = cloudService;
		this.notificationsService = notificationsService;
		this.socketService = socketService;
		businessInfoBorderRef = BusinessInfoBorder;
		_businessInfoBorderHeight = businessInfoBorderRef.Height;
		CurrentInstance = this;
		Debug.WriteLine($"BusinessInfoBorder Height: {_businessInfoBorderHeight}");
	}


	public async void LogOutClicked(object sender, EventArgs e)
	{
		if (IsBusy)
			return;
		IsBusy = true;
		try
		{
			if (cloudService.authToken?.Type == TokenType.Improvised)
			{
				await Navigation.PushAsync(new MainPage(cloudService, notificationsService, socketService));
				return;
			}
			bool confirm = await DisplayAlert("Log Out", "Are you sure you want to log out?", "Yes", "No");
			if (!confirm)
				return;

			ShowAccountProgress("Logging out...");
			var elapsed = Stopwatch.StartNew();
			try
			{
				await cloudService.LogOutUser();
			}
			finally
			{
				Debug.WriteLine($"Session timing: sign-out and guest setup {elapsed.ElapsedMilliseconds} ms");
			}
			UpdateAccountControls();
			if (Shell.Current is AppShell shell)
				await shell.NavigateToHairDosTab();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Error in LogOutClicked: {ex.GetType().Name}");
			await DisplayAlertAsync("Log out", "Unable to finish logging out. Please try again.", "OK");
		}
		finally
		{
			HideAccountProgress();
			IsBusy = false;
		}
	}

	// ~NestedSettingsPage()
	// {
	// 	CurrentInstance = null;
	// 	Debug.WriteLine("NestedSettingsPage instance destroyed.");
	// }

	public async void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
	{
		try
		{
			UpdateAccountControls();
			var session = cloudService.authToken;
			if (CanEditProfile && cloudService.currentUser?.Uid is { Length: > 0 } uid)
			{
				string? image = await cloudService.FetchUserProfileImage(uid);
				if (image is not null && ReferenceEquals(cloudService.authToken, session) && CanEditProfile)
					ProfilePhoto.Source = image;
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Error in NestedSettingsPage_NavigatedTo: {ex.Message}");
			Debug.WriteLine($"Stack Trace: {ex.StackTrace}");
			await DisplayAlert("Error", "An error occurred while navigating to the settings page.", "OK");
		}
	}

	private void UpdateAccountControls()
	{
		bool isAdmin = cloudService.isAdmin;
		BusinessLabel.IsVisible = isAdmin;
		BusinessLabel.IsEnabled = isAdmin;
		businessInfoBorderRef.IsVisible = isAdmin;
		businessInfoBorderRef.IsEnabled = isAdmin;
		businessInfoBorderRef.HeightRequest = isAdmin ? _businessInfoBorderHeight : 0;
		EditProfileButton.IsVisible = CanEditProfile;
		ChangePasswordButton.IsVisible = CanEditProfile && cloudService.authToken?.Type == TokenType.Email;
		bool isGuest = cloudService.authToken?.Type == TokenType.Improvised;
		string? username = CanEditProfile ? cloudService.currentUser?.Username : null;
		Greeting.Text = string.IsNullOrWhiteSpace(username) ? "Welcome to HauseOfH" : $"Hey, {username}!";
		GreetingDetail.Text = isGuest ? "You're browsing as a guest." : "How are you today?";
		ProfilePhoto.Source = "pfp.png";
		LogOutButton.Text = isGuest ? "Log In" : "Log Out";
		DeleteAccountButton.Text = isGuest ? "Delete Data" : "Delete Account";
		LogOutButton.IsEnabled = true;
	}

	private bool CanEditProfile => cloudService.loggedIn &&
		cloudService.authToken?.Type is TokenType.Email or TokenType.Google or TokenType.Apple;

	private async void EditProfileClicked(object sender, EventArgs e)
	{
		if (!CanEditProfile || IsBusy)
			return;
		try
		{
			await Navigation.PushAsync(new NewUserPage(cloudService, editing: true));
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to open profile editor: {ex.GetType().Name}");
			await DisplayAlertAsync("Profile", "Unable to open the profile editor. Please try again.", "OK");
		}
	}

	private async void ChangePasswordClicked(object sender, EventArgs e)
	{
		if (!CanEditProfile || cloudService.authToken is not { Type: TokenType.Email } token || IsBusy)
			return;
		if (string.IsNullOrWhiteSpace(token.email))
		{
			await DisplayAlertAsync("Change password", "Sign in again to confirm your email address, then retry.", "OK");
			return;
		}
		IsBusy = true;
		try
		{
			if (!await DisplayAlertAsync("Change password", $"Send a password reset link to {token.email}?", "Send", "Cancel"))
				return;
			var result = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, object>>("accounts/reset_password",
				new Dictionary<string, object> { ["email"] = token.email }, is_post: true, suppress_errors: true);
			await DisplayAlertAsync("Change password", result?.ContainsKey("message") == true
				? "Check your email for a link to change your password."
				: "Unable to send a reset link. Please try again.", "OK");
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to request password reset: {ex.GetType().Name}");
			await DisplayAlertAsync("Change password", "Unable to send a reset link. Please try again.", "OK");
		}
		finally
		{
			IsBusy = false;
		}
	}


	public async void DeleteAccountClicked(object sender, EventArgs e)
	{
		if (IsBusy || cloudService.authToken is not { } session || string.IsNullOrEmpty(session.firebase_user_id))
			return;
		if (cloudService.isAdmin)
		{
			await DisplayAlert("Error", "You cannot delete the admin account. If you need assistance, let me know", "Okay");
			return;
		}

		IsBusy = true;
		bool deleted = false;
		try
		{
			ShowAccountProgress("Checking your account...");
			var status = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, JsonElement>>("accounts/deletion",
				authenticate_user: true, suppress_errors: true);
			if (status is null || !status.TryGetValue("apple_revocation_required", out var needsApple) ||
				needsApple.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
			{
				await ShowDeletionErrorAsync(status);
				return;
			}
			HideAccountProgress();
			if (!await DisplayAlertAsync("Delete account?",
				"Your profile, photo and salon conversations will be removed. Financial records are retained in Stripe. This cannot be undone.",
				"Delete account", "Cancel"))
				return;
			var data = new Dictionary<string, object> { ["confirm"] = true };
			if (needsApple.GetBoolean())
			{
#if IOS
				var apple = await Microsoft.Maui.Authentication.AppleSignInAuthenticator.AuthenticateAsync();
				if (apple?.Properties.TryGetValue("authorization_code", out var code) != true || string.IsNullOrWhiteSpace(code))
					throw new InvalidOperationException("Apple did not return an authorization code.");
				data["apple_authorization_code"] = code;
#else
				await DisplayAlertAsync("Delete account", "Use the iPhone app to confirm deletion with Apple.", "OK");
				return;
#endif
			}
			if (!ReferenceEquals(cloudService.authToken, session))
				throw new InvalidOperationException("The active session changed during confirmation.");
			ShowAccountProgress("Deleting your account data...");
			var result = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, JsonElement>>("accounts/deletion",
				data, is_post: true, authenticate_user: true, suppress_errors: true);
			if (result is null || !result.TryGetValue("deleted", out var success) || success.ValueKind != JsonValueKind.True)
			{
				await ShowDeletionErrorAsync(result);
				return;
			}
			deleted = true;
			await cloudService.FinishAccountDeletionAsync();
			UpdateAccountControls();
			await Shell.Current.DisplayAlertAsync("Account deleted", "Your account has been deleted.", "OK");
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to complete account deletion: {ex.GetType().Name}");
			await DisplayAlertAsync("Delete account", deleted
				? "Your account was deleted, but this device could not finish signing out. Restart the app."
				: "Deletion could not be confirmed. Reopen Settings and try again.", "OK");
		}
		finally
		{
			HideAccountProgress();
			IsBusy = false;
		}
	}

	private void ShowAccountProgress(string message)
	{
		AccountProgressText.Text = message;
		AccountProgress.IsVisible = true;
		MainLayout.IsEnabled = false;
	}

	private void HideAccountProgress()
	{
		AccountProgress.IsVisible = false;
		MainLayout.IsEnabled = true;
	}

	private async void OpenStripeDashboard(object sender, EventArgs e)
	{
		if (!cloudService.isAdmin || IsBusy)
			return;
		try
		{
			if (await Launcher.Default.TryOpenAsync(new Uri("https://dashboard.stripe.com/")))
				return;
		}

		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to open Stripe Dashboard: {ex.GetType().Name}");
		}
		await DisplayAlertAsync("Stripe Dashboard", "Unable to open the dashboard. Visit dashboard.stripe.com in your browser.", "OK");
	}

	private async void ExportTransactionReport(object sender, EventArgs e)
	{
		if (!cloudService.isAdmin || IsBusy)
			return;
		IsBusy = true;
		var session = cloudService.authToken;
		try
		{
			string? startText = await DisplayPromptAsync("Transaction report",
				"Start date (YYYY-MM-DD).", "Continue", "Cancel",
				initialValue: DateOnly.FromDateTime(DateTime.Today).AddMonths(-1).ToString("yyyy-MM-dd"),
				maxLength: 10);
			if (startText is null)
				return;
			string? endText = await DisplayPromptAsync("Transaction report",
				"End date (YYYY-MM-DD).", "Export", "Cancel",
				initialValue: DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd"),
				maxLength: 10);
			if (endText is null)
				return;
			if (!TransactionReport.TryParseRange(startText, endText, out DateOnly start, out DateOnly end))
			{
				await DisplayAlertAsync("Transaction report",
					"Enter a valid date range of at most 366 days.", "OK");
				return;
			}
			ShowAccountProgress("Generating transaction report...");
			string csv = await FirebaseService.GetTransactionReportAsync(start, end);
			if (!ReferenceEquals(cloudService.authToken, session) || !cloudService.isAdmin)
				throw new InvalidOperationException("The active owner session changed.");
			string path = Path.Combine(FileSystem.CacheDirectory, TransactionReport.FileName(start, end));
			await File.WriteAllTextAsync(path, csv);
			await Share.Default.RequestAsync(new ShareFileRequest
			{
				Title = "HauseOfH transaction report",
				File = new ShareFile(path)
			});
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to export transaction report: {ex.GetType().Name}");
			if (ReferenceEquals(cloudService.authToken, session) && cloudService.isAdmin)
				await DisplayAlertAsync("Transaction report",
					"Unable to generate the report. Please try again.", "OK");
		}
		finally
		{
			HideAccountProgress();
			IsBusy = false;
		}
	}

	private async void ManageCalendarClosures(object sender, EventArgs e)
	{
		if (!cloudService.isAdmin || IsBusy)
			return;
		IsBusy = true;
		var session = cloudService.authToken;
		try
		{
			ShowAccountProgress("Loading calendar closures...");
			var data = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, JsonElement>>(
				"appointments/closures", authenticate_user: true, suppress_errors: true);
			HideAccountProgress();
			if (data is null || !data.TryGetValue("closures", out var list) || list.ValueKind != JsonValueKind.Object)
			{
				await DisplayAlertAsync("Calendar closures", "Unable to load upcoming closures. Please try again.", "OK");
				return;
			}
			var closures = list.Deserialize<Dictionary<string, string?>>()!;
			const string newClosure = "Block another date";
			string? selected = await DisplayActionSheetAsync("Upcoming closures (London dates)", "Cancel", null,
				[newClosure, .. closures.Keys.OrderBy(key => key, StringComparer.Ordinal)]);
			if (selected is null || selected == "Cancel")
				return;
			bool creating = selected == newClosure;
			string? date = creating ? await DisplayPromptAsync("Block a date", "Enter a London date (YYYY-MM-DD).",
				initialValue: BusinessTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), maxLength: 10) : selected;
			if (date is null)
				return;
			if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
			{
				await DisplayAlertAsync("Calendar closures", "Enter a date in YYYY-MM-DD format.", "OK");
				return;
			}
			string? action = creating ? "Edit reason" : await DisplayActionSheetAsync(date, "Cancel", "Reopen date", "Edit reason");
			if (action is not ("Edit reason" or "Reopen date"))
				return;
			string? reason = null;
			if (action == "Edit reason")
			{
				closures.TryGetValue(date, out var previous);
				reason = await DisplayPromptAsync("Closure reason",
					"Customers can see this message. Existing appointments will not be changed.",
					initialValue: previous ?? "", maxLength: 240);
				if (reason is null)
					return;
				if (string.IsNullOrWhiteSpace(reason))
				{
					await DisplayAlertAsync("Calendar closures", "Enter a short reason for the closure.", "OK");
					return;
				}
			}
			if (!ReferenceEquals(cloudService.authToken, session) || !cloudService.isAdmin)
				throw new InvalidOperationException("The active owner session changed.");
			ShowAccountProgress("Saving calendar closure...");
			var result = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, JsonElement>>("appointments/closures",
				new() { ["date"] = date, ["reason"] = JsonSerializer.SerializeToElement(reason) },
				is_post: true, authenticate_user: true, suppress_errors: true);
			HideAccountProgress();
			string message = result is not null && result.TryGetValue("saved", out var saved) && saved.ValueKind == JsonValueKind.True
				? "Calendar updated."
				: result is not null && result.TryGetValue("error", out var error) && error.ValueKind == JsonValueKind.String
					? error.GetString()! : "Unable to update the calendar. Please try again.";
			await DisplayAlertAsync("Calendar closures", message, "OK");
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to manage calendar closures: {ex.GetType().Name}");
			await DisplayAlertAsync("Calendar closures", "Unable to manage calendar closures. Please try again.", "OK");
		}
		finally
		{
			HideAccountProgress();
			IsBusy = false;
		}
	}

	private Task ShowDeletionErrorAsync(Dictionary<string, JsonElement>? response) =>
		DisplayAlertAsync("Delete account",
			response is not null && response.TryGetValue("error", out var error) && error.ValueKind == JsonValueKind.String
				? error.GetString()! : "Deletion could not be confirmed. Please try again.", "OK");

	private async void Start_Onboarding(object sender, EventArgs e)
	{
		if (!cloudService.isAdmin)
		{
			await DisplayAlert("Error", "Only the business owner can manage Stripe onboarding.", "Okay");
			return;
		}
		try
		{
			await Navigation.PushAsync(new StripeAccountFormPage(_isModal: false));
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to open Stripe onboarding: {ex.Message}");
			await DisplayAlert("Error", "Unable to open Stripe onboarding. Please try again.", "Okay");
		}
	}
}
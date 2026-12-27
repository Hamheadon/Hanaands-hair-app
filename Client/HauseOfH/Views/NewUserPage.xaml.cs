using System.Diagnostics;
using System.Text.RegularExpressions;
using Firebase.Database.Query;
using HauseOfH.Model;
using HauseOfH.Service;

namespace HauseOfH.Views;

public partial class NewUserPage : ContentPage
{
	private readonly CloudService? cloudService;
	private readonly string? profileUid;
	private readonly bool editing;
	private string? selectedImage;
	private bool selectingImage;

	public NewUserPage(CloudService cloudService, bool editing = false) : this()
	{
		this.cloudService = cloudService;
		this.editing = editing;
		profileUid = cloudService.currentUser?.Uid;
		if (editing)
		{
			Title = "Edit profile";
			un_entry.Text = cloudService.currentUser?.Username;
			FinishSetupButton.Text = "Save changes";
		}
	}

	public NewUserPage() => InitializeComponent();

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		if (editing && cloudService is not null && selectedImage is null && profileUid is not null)
		{
			string? image = await cloudService.FetchUserProfileImage(profileUid);
			if (selectedImage is null && !IsBusy && image is not null)
				newPfp.Source = image;
		}
	}

	private async void PickImage(object sender, EventArgs e)
	{
		if (selectingImage || IsBusy)
			return;
		selectingImage = true;
		try
		{
			string? path = await ExtraFuncs.selectImage(sender, e);
			if (path is not null)
			{
				string? previous = selectedImage;
				selectedImage = path;
				newPfp.Source = path;
				if (previous is not null)
					File.Delete(previous);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to select profile image: {ex.GetType().Name}");
			await DisplayAlertAsync("Profile image", "Unable to select this image. Please try again.", "OK");
		}
		finally
		{
			selectingImage = false;
		}
	}

	public async void FinishSetupClicked(object sender, EventArgs e) => await SaveProfileAsync();

	private async Task SaveProfileAsync()
	{
		if (IsBusy || selectingImage)
			return;
		ProfileForm.IsEnabled = false;
		IsBusy = true;
		ProfileProgress.IsVisible = true;
		bool usernameSaved = false;
		try
		{
			if (cloudService is not { currentUser: { } user } service ||
				string.IsNullOrEmpty(profileUid) || !IsCurrentProfile(user))
			{
				await DisplayAlertAsync("Profile", "Your account changed. Reopen the profile page and try again.", "OK");
				return;
			}

			bool usernameChanged = !editing || !string.Equals(un_entry.Text?.Trim(), user.Username, StringComparison.Ordinal);
			if (usernameChanged && !await ValidateUsernameAsync())
				return;

			if (!IsCurrentProfile(user))
				throw new InvalidOperationException("The active profile changed while checking the username.");

			var firebase = FirebaseService.getInstance();
			if (usernameChanged)
			{
				if (editing)
				{
					await firebase.db_client.Child("users").Child(profileUid)
						.PatchAsync(new { Username = un_entry.Text });
					user.Username = un_entry.Text;
					usernameSaved = true;
					await service.saveData();
				}
				else
				{
					user.Username = un_entry.Text;
					await firebase.createUserInDB(user);
				}
			}

			if (selectedImage is { } image)
			{
				await using (var stream = File.OpenRead(image))
					await firebase.UploadUserProfileImageAsync(profileUid, stream);
				if (editing)
					service.InvalidateProfileImage(profileUid);
				selectedImage = null;
				File.Delete(image);
			}

			if (editing)
				await Navigation.PopAsync();
			else
			{
				await service.doPostAuthentication();
				if (service.loggedIn)
					await Navigation.PopToRootAsync();
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to save profile: {ex.GetType().Name}");
			await DisplayAlertAsync("Profile", usernameSaved
				? "Your username was saved, but the rest of the update did not finish. Please try again."
				: "Unable to save the profile. Please try again.", "OK");
		}
		finally
		{
			IsBusy = false;
			ProfileProgress.IsVisible = false;
			ProfileForm.IsEnabled = true;
		}
	}

	private bool IsCurrentProfile(User user) =>
		cloudService is { } service && ReferenceEquals(service.currentUser, user) && user.Uid == profileUid &&
		(!editing || (service.loggedIn && service.authToken?.Type is TokenType.Email or TokenType.Google or TokenType.Apple));

	private async Task<bool> CheckUsernameAsync()
	{
		var matches = await FirebaseService.getInstance().db_client.Child("users")
			.OrderBy("Username").EqualTo(un_entry.Text.Trim().ToLowerInvariant())
			.OnceSingleAsync<Dictionary<string, User>>();
		return matches is null || matches.Keys.All(uid => uid == profileUid);
	}

	private async Task<bool> ValidateUsernameAsync()
	{
		un_entry.Text = un_entry.Text?.Trim().ToLowerInvariant();
		string? error = un_entry.Text switch
		{
			null or "" => "Please enter a username.",
			{ Length: < 3 or > 20 } => "Usernames must be between 3 and 20 characters long.",
			var username when !Regex.IsMatch(username, @"\A[a-z0-9_]+\z") =>
				"Usernames can only contain letters, numbers, and underscores.",
			_ => null,
		};
		if (error is null && !await CheckUsernameAsync())
			error = "That username is taken.";
		if (error is null)
			return true;
		await DisplayAlertAsync("Username", error, "OK");
		return false;
	}
}

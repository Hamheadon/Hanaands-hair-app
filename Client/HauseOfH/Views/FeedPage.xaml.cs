using HauseOfH.Model;
using HauseOfH.Service;
using System.Collections.ObjectModel;
using Firebase.Database.Query;
using System.Diagnostics;
namespace HauseOfH.Views;

public sealed class FeedAnnouncement(string text)
{
	public string Text { get; } = text;
}

public partial class FeedPage : ContentPage
{

	public ObservableCollection<FeedAnnouncement> Announcements { get; } = new();
	private bool isLoading;
	private bool isEditing;
	private bool hasLoaded;
	private bool CanEdit => Shell.Current is AppShell { CanEditFeed: true };
	public FeedPage()
	{
		InitializeComponent();
		BindingContext = this;
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		FeedEditor.IsVisible = CanEdit;
		PoliciesCollectionView.SelectionMode = CanEdit ? SelectionMode.Single : SelectionMode.None;
		if (!hasLoaded)
			await RefreshPoliciesAsync();
	}

	private async Task DownloadPolicies()
	{
		if (FirebaseService.instance == null)
		{
			FirebaseService.CreateInstance(new Token());
		}
		FirebaseService firebaseService = FirebaseService.getInstance();
		var firebaseClient = firebaseService.db_client;
		List<string> policies = await firebaseClient.Child("policies").OnceSingleAsync<List<string>>();
		string heading = await firebaseClient.Child("feedHeading").OnceSingleAsync<string>();
		ShowAnnouncements(policies ?? []);
		FeedHeading.Text = heading ?? "Welcome to HauseOfH!";
		hasLoaded = true;
		try
		{
			string url = await firebaseService.storage.Child("meta").Child("logo.png").GetDownloadUrlAsync();
			string img_path = Path.Combine(FileSystem.AppDataDirectory, "logo.png");
			await ExtraFuncs.downloadImage(url, img_path);
			InfoImage.Source = ImageSource.FromFile(img_path);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to load feed logo: {ex.GetType().Name}");
			InfoImage.Source = ImageSource.FromFile("logo.png");
			await DisplayAlert("Feed", "The logo could not be refreshed. The feed content is still available.", "OK");
		}
		finally
		{
			InfoImage.IsAnimationPlaying = false;
		}
	}
	private async Task RefreshPoliciesAsync()
	{
		if (isLoading || isEditing)
		{
			PoliciesRefreshView.IsRefreshing = false;
			return;
		}
		isLoading = true;
		try
		{
			await DownloadPolicies();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to load feed: {ex.GetType().Name}");
			if (InfoImage.IsAnimationPlaying)
			{
				InfoImage.IsAnimationPlaying = false;
				InfoImage.Source = ImageSource.FromFile("logo.png");
			}
			await DisplayAlert("Feed", "Unable to load the feed. Please sign in if prompted, then pull to refresh.", "OK");
		}
		finally
		{
			isLoading = false;
			PoliciesRefreshView.IsRefreshing = false;
		}
	}
	private async void PoliciesRefreshView_Refreshing(object sender, EventArgs e) => await RefreshPoliciesAsync();

	private void ShowAnnouncements(IEnumerable<string> texts)
	{
		Announcements.Clear();
		foreach (string text in texts)
			Announcements.Add(new FeedAnnouncement(text));
	}

	private async void EditHeading(object sender, EventArgs e) => await EditFeedAsync(async () =>
	{
		string? heading = await PromptAsync("Feed heading", FeedHeading.Text ?? "", 120);
		if (heading is null || !CanEdit)
			return;
		await FirebaseService.instance_db().Child("feedHeading").PutAsync<string>(heading);
		FeedHeading.Text = heading;
	});

	private async void AddAnnouncement(object sender, EventArgs e) => await EditFeedAsync(async () =>
	{
		string? text = await PromptAsync("New announcement", "", 1000);
		if (text is not null)
			await SaveAnnouncementsAsync([.. Announcements.Select(item => item.Text), text]);
	});

	private async void AnnouncementSelected(object sender, SelectionChangedEventArgs e)
	{
		if (e.CurrentSelection.FirstOrDefault() is not FeedAnnouncement selected)
			return;
		PoliciesCollectionView.SelectedItem = null;
		await EditFeedAsync(async () =>
		{
			int index = Announcements.IndexOf(selected);
			if (index < 0)
				return;
			var texts = Announcements.Select(item => item.Text).ToList();
			string? action = await DisplayActionSheetAsync("Announcement", "Cancel", "Remove", "Edit", "Notify customers");
			if (action == "Notify customers")
			{
				await NotifyCustomersAsync(selected.Text);
				return;
			}
			if (action == "Edit")
			{
				string? text = await PromptAsync("Edit announcement", selected.Text, 1000);
				if (text is null)
					return;
				texts[index] = text;
			}
			else if (action == "Remove" && await DisplayAlertAsync("Remove announcement", "Remove this announcement from the feed?", "Remove", "Cancel"))
			{
				texts.RemoveAt(index);
			}
			else
			{
				return;
			}
			await SaveAnnouncementsAsync(texts);
		});
	}

	private async Task NotifyCustomersAsync(string text)
	{
		if (!await DisplayAlertAsync("Notify customers", "Send this announcement to customers subscribed to salon notifications?", "Send", "Cancel")
			|| !CanEdit)
			return;
		var result = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, string>>("notifications/publish",
			new Dictionary<string, object>
			{
				["topic"] = "hairDo",
				["title"] = "HauseOfH announcement",
				["body"] = text,
				["data"] = new Dictionary<string, string> { ["page"] = "//Feed" }
			}, is_post: true, authenticate_user: true, suppress_errors: true);
		await DisplayAlertAsync("Notify customers", result?.ContainsKey("message") == true
			? "Announcement submitted for delivery."
			: "Delivery could not be confirmed. Check before sending it again.", "OK");
	}

	private async Task<string?> PromptAsync(string title, string initial, int maxLength)
	{
		string? value = (await DisplayPromptAsync(title, "Enter the text to show on the feed.",
			"Save", "Cancel", maxLength: maxLength, initialValue: initial))?.Trim();
		if (value == "")
			await DisplayAlertAsync("Feed", "Please enter some text.", "OK");
		return string.IsNullOrEmpty(value) ? null : value;
	}

	private async Task SaveAnnouncementsAsync(List<string> texts)
	{
		if (!CanEdit)
			return;
		var node = FirebaseService.instance_db().Child("policies");
		var latest = await node.OnceSingleAsync<List<string>>();
		if (!(latest ?? []).SequenceEqual(Announcements.Select(item => item.Text)))
		{
			ShowAnnouncements(latest ?? []);
			await DisplayAlertAsync("Feed", "Another device changed the feed. Review the latest announcements and try again.", "OK");
			return;
		}
		if (texts.Count == 0)
			await node.DeleteAsync();
		else
			await node.PutAsync(texts);
		ShowAnnouncements(texts);
	}

	private async Task EditFeedAsync(Func<Task> edit)
	{
		if (!CanEdit || isLoading || isEditing)
			return;
		if (!hasLoaded)
		{
			await DisplayAlertAsync("Feed", "Pull to refresh the feed before editing.", "OK");
			return;
		}
		isEditing = true;
		try
		{
			await edit();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Unable to update feed: {ex.GetType().Name}");
			await DisplayAlertAsync("Feed", "The change could not be saved. Refresh the feed and try again.", "OK");
		}
		finally
		{
			isEditing = false;
		}
	}
}
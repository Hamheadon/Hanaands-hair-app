using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Firebase.Database.Query;
using HauseOfH.Model;
using HauseOfH.Service;
using HauseOfH.ViewModel;

namespace HauseOfH.Views;

public partial class UsersPage : ContentPage
{
	private readonly CloudService cloudService;

	public ObservableCollection<UserViewModel> Users { get; private set; } = new ObservableCollection<UserViewModel>();

	public ICommand StartChatCommand => new AsyncRelayCommand<UserViewModel>(async (user) =>
	{
		try
		{
			if (user != null)
			{
				Chat targetChat = cloudService.chats_cache.FirstOrDefault(c => c.Value.CustomerID == user.user.Uid).Value;
				if (targetChat != null)
				{
					await Shell.Current.GoToAsync(nameof(ChatPage), true, new Dictionary<string, object>
					{
						{ "chat", targetChat }
					});
				}
				else
				{
					await Shell.Current.GoToAsync(nameof(ChatPage), true, new Dictionary<string, object>
					{
						{ "userID", user.user.Uid }
					});
				}
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Error starting chat: {ex.Message}");
			await DisplayAlert("Error", "An error occurred while starting the chat. Please try again.", "OK");
		}
	});

	public UsersPage(CloudService cloudService)
	{
		InitializeComponent();
		BindingContext = this;
		this.cloudService = cloudService;
		LoadUsers();
	}

	public async void LoadUsers()
	{
		var users = await FirebaseService.getInstance().db_client
			.Child("users")
			.OnceSingleAsync<Dictionary<string, User>>();
		if (users == null)
		{
			Debug.WriteLine("No users found in the database.");
			return;
		}
		users.Remove(cloudService.currentUser.Uid); // Remove current user from the list
		Users.Clear(); // Clear existing users in the collection
		foreach (var user in users)
		{
			Users.Add(new UserViewModel(user.Value, cloudService));
		}
	}

	public void ContentPage_NavigatedTo(object sender, NavigatedToEventArgs e)
	{
		usersCollectionView.SelectedItem = null;
	}
}
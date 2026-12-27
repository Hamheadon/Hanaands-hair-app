using System.Diagnostics;
using HauseOfH.Service;

namespace HauseOfH.Views;

public partial class ContactVerifierPage : ContentPage
{
	private Func<Task> PostAuthAction;

	private string Email = string.Empty;
	public ContactVerifierPage(Func<Task> postAuthAction, string email)
	{
		Email = email;
		PostAuthAction = postAuthAction;
		InitializeComponent();
	}

	public async void OnNavigatedTo(System.Object sender, NavigatedToEventArgs e)
	{
		Debug.WriteLine("ContactVerifierPage OnNavigatedTo");
		try
		{
			Dictionary<string, object>? response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, object>>("accounts/verification/email", headers: new Dictionary<string, object>
		{
			{"X-Email", Email}
		}, is_post: false, authenticate_user: true);
			if (response == null || !response.ContainsKey("message"))
			{
				await DisplayAlert("Verification request error", "There was an error processing your verification request. Please try again later.", "OK");
			}
			Debug.WriteLine($"ContactVerifierPage OnNavigatedTo response: {response}");
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Error in ContactVerifierPage OnNavigatedTo: {ex.StackTrace}");
			await DisplayAlert("Verification request error", "There was an error processing your verification request. Please try again later.", "OK");
		}
		finally
		{
			this.IsEnabled = true;
		}

	}
	public async void OnBackClicked(System.Object sender, System.EventArgs e)
	{
		this.IsEnabled = false;
		await Shell.Current.Navigation.PopModalAsync();
	}

	public async void OnVerifyClicked(System.Object sender, System.EventArgs e)
	{
		this.IsEnabled = false;
		Dictionary<string, object>? response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, object>>("accounts/verification/email", new Dictionary<string, object>
		{
			{"email", Email. Trim() },
			{"code", verificationCodeEntry.Text?.Trim() ?? "" }
		}, is_post: true, authenticate_user: true);

		if (response == null || !response.ContainsKey("message"))
		{
			if (response != null && response.ContainsKey("error"))
			{
				await DisplayAlert("Verification error", response["error"].ToString(), "OK");
			}
			else
			{
				await DisplayAlert("Verification error", "There was an error processing your verification request. Please try again later.", "OK");
			}
			this.IsEnabled = true;
			return;
		}

		//await DisplayAlert("Verification successful", response["message"].ToString(), "OK");

		if (PostAuthAction != null)
			await PostAuthAction();


	}

}
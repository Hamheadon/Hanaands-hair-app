namespace HauseOfH.Controls;
using System.Diagnostics;

public partial class CustomWebView : ContentPage
{
	public string terminalRedirectUrl { get; set; }

	public Dictionary<string, Action> OnRedirectActions { get; set; }

	private bool isModal = false;
	public CustomWebView()
	{
		InitializeComponent();
	}

	public CustomWebView(string url, Dictionary<string, Action> onRedirectActions, string terminalRedirectUrl = null, bool isModal = false)
	{
		InitializeComponent();
		webView.Source = url;
		this.isModal = isModal;
		webView.Navigating += WebView_Navigating;
		OnRedirectActions = onRedirectActions;
		this.terminalRedirectUrl = terminalRedirectUrl;
	}

	private async void WebView_Navigating(object sender, WebNavigatingEventArgs e)
	{
		try
		{
			if (!string.IsNullOrEmpty(terminalRedirectUrl) && e.Url.Contains(terminalRedirectUrl))
			{
				try
				{
					await Navigation.PopAsync();
				}
				catch (Exception ex2)
				{
					await Navigation.PopModalAsync();
				}
				e.Cancel = true;
			}
			if (OnRedirectActions.ContainsKey(e.Url))
			{
				OnRedirectActions[e.Url]();
				e.Cancel = true;
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Error in WebView_Navigating: {ex.Message}");
			Debug.WriteLine($"Stack Trace: {ex.StackTrace}");
			await DisplayAlert("Error", "An error occurred while navigating. Please try again.", "OK");
			e.Cancel = true;
		}

	}

	private void Back_Button_Clicked(object sender, EventArgs e)
	{
		if (webView.CanGoBack)
		{
			webView.GoBack();
		}
	}

	private void Forward_Button_Clicked(object sender, EventArgs e)
	{
		if (webView.CanGoForward)
		{
			webView.GoForward();
		}
	}
	private async void Exit_Button_Clicked(object sender, EventArgs e)
	{

		if (isModal)
		{
			try
			{
				await Shell.Current.Navigation.PopModalAsync();
			}
			catch (Exception ex)
			{
				Debug.WriteLine($"Error popping modal: {ex.Message}");
				await DisplayAlert("Error", "An error occurred while closing the web view. Please try again.", "OK");
			}
		}
		else
		{
			try
			{
				await Shell.Current.Navigation.PopAsync();
			}
			catch (Exception ex)
			{
				Debug.WriteLine($"Error popping page: {ex.Message}");
				await DisplayAlert("Error", "An error occurred while closing the web view. Please try again.", "OK");
			}
		}
	}	
}
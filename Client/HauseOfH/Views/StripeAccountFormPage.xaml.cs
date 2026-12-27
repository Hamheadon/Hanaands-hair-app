using System.Diagnostics;
using System.Text.Json;
using HauseOfH.Service;

namespace HauseOfH.Views;

public partial class StripeAccountFormPage : ContentPage
{
    private readonly bool isModal;
    private readonly Func<Task>? postCreationFunc;

    public StripeAccountFormPage(Func<Task>? postCreationFunc = null, bool _isModal = true)
    {
        isModal = _isModal;
        this.postCreationFunc = postCreationFunc;
        InitializeComponent();
    }

    private async void OnStartOnboardingClicked(object sender, EventArgs e)
    {
        IsEnabled = false;
        try
        {
            var response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, string>>(
                "onboarding/create", is_post: true, authenticate_user: true);
            if (response is null || !response.TryGetValue("url", out string? url)
                || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                string message = response?.GetValueOrDefault("error") ?? "Unable to start Stripe onboarding.";
                await DisplayAlert("Stripe onboarding", message, "OK");
                return;
            }
            if (!await Browser.Default.OpenAsync(uri, BrowserLaunchMode.SystemPreferred))
                await DisplayAlert("Stripe onboarding", "Unable to open the browser. Please try again.", "OK");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to start Stripe onboarding: {ex.GetType().Name}");
            await DisplayAlert("Stripe onboarding", "Unable to start onboarding. Please try again.", "OK");
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnCheckStatusClicked(object sender, EventArgs e)
    {
        IsEnabled = false;
        try
        {
            var response = await FirebaseService.DoAutoHTTPRequest<Dictionary<string, JsonElement>>(
                "onboarding/complete", is_post: true, authenticate_user: true);
            if (response is null)
            {
                await DisplayAlert("Stripe onboarding", "Unable to check onboarding status.", "OK");
                return;
            }
            if (!response.TryGetValue("active", out JsonElement active)
                || active.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                string message = response.TryGetValue("error", out JsonElement error)
                    ? error.ToString() : "Unable to check onboarding status.";
                await DisplayAlert("Stripe onboarding", message, "OK");
                return;
            }
            if (!active.GetBoolean())
            {
                await DisplayAlert("Stripe onboarding", "Stripe has not yet enabled charges. Complete onboarding and check again.", "OK");
                return;
            }
            string status = response.TryGetValue("message", out JsonElement statusMessage)
                ? statusMessage.ToString() : "Stripe has enabled charges for your account.";
            await DisplayAlert("Stripe onboarding", status, "OK");
            if (postCreationFunc is not null)
                await postCreationFunc();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to check Stripe onboarding: {ex.GetType().Name}");
            await DisplayAlert("Stripe onboarding", "Unable to check onboarding status. Please try again.", "OK");
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnBackClicked(object sender, EventArgs e)
    {
        try
        {
            if (isModal)
                await Navigation.PopModalAsync();
            else
                await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to close Stripe onboarding: {ex.GetType().Name}");
            await DisplayAlert("Stripe onboarding", "Unable to return to settings.", "OK");
        }
    }
}

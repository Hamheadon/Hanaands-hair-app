using System;
using System.Diagnostics;
using HauseOfH.Service;
using Plugin.Firebase.CloudMessaging;
namespace HauseOfH.Platforms.iOS;

public class NotificationsService: INotificationsService
{
    public async Task RefreshTokenAsync(string user_id)
    {
        // await Shell.Current.DisplayAlert("Refreshing Token", "Attempting to refresh Firebase Cloud Messaging token...", "OK");
        await CrossFirebaseCloudMessaging.Current.CheckIfValidAsync();
        try
        {
            var token = await CrossFirebaseCloudMessaging.Current.GetTokenAsync();
            if (string.IsNullOrEmpty(token))
            {
                // throw new Exception("Failed to retrieve Firebase Cloud Messaging token.");
                // Debug.WriteLine("Failed to retrieve Firebase Cloud Messaging token.");
                //  await Shell.Current.DisplayAlert("Error", "Failed to retrieve Firebase Cloud Messaging token.", "OK");
                await Task.Delay(2000);
                RefreshTokenAsync(user_id);
            }
            // await Shell.Current.DisplayAlert("Token Retrieved", "Firebase Cloud Messaging token retrieved successfully.", "OK");
            await FirebaseService.DoAutoHTTPRequest<object>("notifications/register", request_data: new Dictionary<string, object>
            {
                { "user_id", user_id },
                { "token", token }
            }, is_post: true, authenticate_user: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error refreshing Firebase Cloud Messaging token: " + ex.Message);
            // await Shell.Current.DisplayAlert("Error", "Failed to refresh Firebase Cloud Messaging token. Please try again later.", "OK");
            await Task.Delay(1000);
            await RefreshTokenAsync(user_id);
        }
    }
    

    public async Task RequestNotificationPermissionAsync()
    {
        await CrossFirebaseCloudMessaging.Current.CheckIfValidAsync();
    }
        
    public async Task UnsubscribeDevice()
    {
        await CrossFirebaseCloudMessaging.Current.CheckIfValidAsync();
        var token = await CrossFirebaseCloudMessaging.Current.GetTokenAsync();
        if (string.IsNullOrEmpty(token))
        {
            // throw new Exception("Failed to retrieve Firebase Cloud Messaging token.");
        }
        await FirebaseService.DoAutoHTTPRequest<object>("notifications/unregister", request_data: new Dictionary<string, object>
        {
            { "token", token }
        }, is_post: true, authenticate_user: true);
    }
}

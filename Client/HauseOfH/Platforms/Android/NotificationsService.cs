using System;
using HauseOfH.Service;
using Plugin.Firebase.CloudMessaging;
namespace HauseOfH.Platforms.Android;

public class NotificationsService : INotificationsService
{
    public async Task RefreshTokenAsync(string user_id)
    {
        await CrossFirebaseCloudMessaging.Current.CheckIfValidAsync();
        var token = await CrossFirebaseCloudMessaging.Current.GetTokenAsync();
        if (string.IsNullOrEmpty(token))
        {
            throw new Exception("Failed to retrieve Firebase Cloud Messaging token.");
        }
        await FirebaseService.DoAutoHTTPRequest<object>("notifications/register", request_data: new Dictionary<string, object>
        {
            { "user_id", user_id },
            { "token", token }
        }, is_post: true, authenticate_user: true);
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
            throw new Exception("Failed to retrieve Firebase Cloud Messaging token.");
        }
        await FirebaseService.DoAutoHTTPRequest<object>("notifications/unregister", request_data: new Dictionary<string, object>
        {
            { "token", token }
        }, is_post: true, authenticate_user: true);
    }


}

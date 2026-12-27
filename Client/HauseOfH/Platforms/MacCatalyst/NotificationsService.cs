using System;
using System.Diagnostics;
using HauseOfH.Service;
namespace HauseOfH.Platforms.MacCatalyst;

public class NotificationsService : INotificationsService
{
    public async Task RefreshTokenAsync(string user_id)
    {
        Debug.WriteLine("NotificationsService: RefreshTokenAsync called");
        // Mac Catalyst does not support Firebase Cloud Messaging directly.
    }

    public Task RequestNotificationPermissionAsync()
    {
        Debug.WriteLine("NotificationsService: RequestNotificationPermissionAsync called");
        // Mac Catalyst does not support Firebase Cloud Messaging directly.
        return Task.CompletedTask;
    }

    public async Task UnsubscribeDevice()
    {
        Debug.WriteLine("NotificationsService: UnsubscribeDevice called");
    }
}
using Plugin.Firebase.CloudMessaging;
using Plugin.Firebase.CloudMessaging.Platforms.iOS.Extensions;
using Plugin.LocalNotification.Platforms;
using UserNotifications;

namespace HauseOfH.Platforms.iOS;

internal sealed class RemoteAndLocalNotificationDelegate : UserNotificationCenterDelegate
{
    private static FirebaseCloudMessagingImplementation FirebaseDelegate =>
        (FirebaseCloudMessagingImplementation)CrossFirebaseCloudMessaging.Current;

    public override void DidReceiveNotificationResponse(
        UNUserNotificationCenter center, UNNotificationResponse response, Action completionHandler)
    {
        if (response.Notification.Request.Trigger is UNPushNotificationTrigger)
            FirebaseDelegate.DidReceiveNotificationResponse(center, response, completionHandler);
        else
            base.DidReceiveNotificationResponse(center, response, completionHandler);
    }

    public override void WillPresentNotification(
        UNUserNotificationCenter center, UNNotification notification,
        Action<UNNotificationPresentationOptions> completionHandler)
    {
        if (notification.Request.Trigger is UNPushNotificationTrigger)
        {
            var foreground = notification.ToFCMNotification();
            if (AppShell.TryReceiveRemoteForeground(foreground) || foreground.IsSilentInForeground)
            {
                FirebaseDelegate.OnNotificationReceived(foreground);
                completionHandler(UNNotificationPresentationOptions.None);
            }
            else
                FirebaseDelegate.WillPresentNotification(center, notification, completionHandler);
        }
        else
            base.WillPresentNotification(center, notification, completionHandler);
    }
}

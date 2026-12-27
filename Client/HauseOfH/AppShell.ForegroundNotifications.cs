#if IOS || ANDROID
using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using HauseOfH.Service;
using HauseOfH.Views;
using Plugin.Firebase.CloudMessaging;
#if ANDROID
using Plugin.Firebase.CloudMessaging.EventArgs;
#endif
using Plugin.LocalNotification;
using Plugin.LocalNotification.EventArgs;

namespace HauseOfH;

public partial class AppShell
{
    private volatile bool notificationWindowActive;
    private static volatile AppShell? foregroundNotificationShell;

    internal void SetNotificationForeground(bool active)
    {
        notificationWindowActive = active;
        UpdateForegroundNotificationHooks();
    }

    private void UpdateForegroundNotificationHooks()
    {
        bool active = notificationWindowActive && notificationNavigationReady;
        foregroundNotificationShell = active ? this : null;
        LocalNotificationCenter.Current.NotificationReceiving = active ? OnLocalNotificationReceiving : null;
#if ANDROID
        CrossFirebaseCloudMessaging.Current.NotificationReceived -= OnAndroidNotificationReceived;
        if (active)
            CrossFirebaseCloudMessaging.Current.NotificationReceived += OnAndroidNotificationReceived;
        FirebaseCloudMessagingImplementation.ShowLocalNotificationAction = active ? static _ => { } : null;
#endif
    }

    internal void DisposeForegroundNotifications() => SetNotificationForeground(false);

    private Task<NotificationEventReceivingArgs> OnLocalNotificationReceiving(NotificationRequest request)
    {
        string? data = request.ReturningData;
        bool appointment = data?.StartsWith(AppointmentReminders.Tag, StringComparison.Ordinal) == true;
        bool handled = TryQueueForegroundAlert(request.Title, request.Description,
            appointment ? nameof(AppointmentDetails) : null,
            appointment ? JsonSerializer.Serialize(new { AppointmentID = data![AppointmentReminders.Tag.Length..] }) : null);
        return Task.FromResult(new NotificationEventReceivingArgs { Request = request, Handled = handled });
    }

#if ANDROID
    private void OnAndroidNotificationReceived(object? sender, FCMNotificationReceivedEventArgs args) =>
        TryReceiveRemoteForeground(args.Notification);
#endif

    internal static bool TryReceiveRemoteForeground(FCMNotification notification)
    {
        if (foregroundNotificationShell is not { } shell)
            return false;
        string? route = null, payload = null;
        notification.Data?.TryGetValue("page", out route);
        notification.Data?.TryGetValue("pageData", out payload);
        return shell.TryQueueForegroundAlert(notification.Title, notification.Body, route, payload,
            notification.IsSilentInForeground);
    }

    private bool TryQueueForegroundAlert(string? title, string? body, string? route, string? payload, bool silent = false)
    {
        if (!ReferenceEquals(foregroundNotificationShell, this))
            return false;
        MainThread.BeginInvokeOnMainThread(() => _ = ShowForegroundAlertAsync(title, body, route, payload, silent));
        return true;
    }

    private ChatPage? FocusedChat => Navigation.ModalStack.Count == 0 ? CurrentPage as ChatPage : null;

    private async Task ShowForegroundAlertAsync(string? title, string? body, string? route, string? payload, bool silent)
    {
        try
        {
            if (!ReferenceEquals(foregroundNotificationShell, this))
                return;
            var session = accountCloudService.authToken;
            NotificationDestination? destination = null;
            if (route is not null)
            {
                try { destination = NotificationDestination.Parse(route, payload); }
                catch (Exception ex) when (ex is JsonException or FormatException)
                {
                    Debug.WriteLine($"Ignoring invalid foreground notification route: {ex.GetType().Name}");
                    if (route == nameof(ChatPage))
                        return;
                }
            }
            if (destination is { Route: nameof(ChatPage), Id: { } chatId })
            {
                if (!accountCloudService.loggedIn)
                    return;
                if (FocusedChat?.IsShowingChat(chatId) == true)
                    silent = true;
                try
                {
                    var chat = await accountCloudService.SyncPushedChatAsync(chatId);
                    if (chat is null)
                        return;
                    silent |= FocusedChat?.IsShowingChat(chat.chatID) == true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to synchronize foreground chat: {ex.GetType().Name}");
                    // Do not present private content for a conversation this session could not verify.
                    return;
                }
            }
            if (silent || !ReferenceEquals(foregroundNotificationShell, this) ||
                !ReferenceEquals(session, accountCloudService.authToken))
                return;
            string message = string.Join("\n", new[] { title, body }.Where(text => !string.IsNullOrWhiteSpace(text)));
            if (message.Length == 0)
                return;
            var resources = Application.Current!.Resources;
            bool dark = Application.Current.RequestedTheme == AppTheme.Dark;
            var options = new SnackbarOptions
            {
                BackgroundColor = (Color)resources[dark ? "SalonGreenSurfaceDark" : "SalonGreenSurfaceLight"],
                TextColor = dark ? Colors.White : (Color)resources["SalonGreenTextLight"],
                ActionButtonTextColor = (Color)resources[dark ? "SalonGreenAccentDark" : "SalonGreen"],
                CornerRadius = new CornerRadius(12)
            };
            Action? open = destination is null ? null : () =>
            {
                if (!ReferenceEquals(foregroundNotificationShell, this) ||
                    !ReferenceEquals(session, accountCloudService.authToken))
                    return;
                notificationRoutes.Enqueue((route!, payload));
                _ = OpenQueuedNotificationsAsync();
            };
            await Snackbar.Make(message, open, open is null ? "" : "Open", TimeSpan.FromSeconds(5), options).Show();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to show in-app notification: {ex.GetType().Name}");
        }
    }
}
#endif

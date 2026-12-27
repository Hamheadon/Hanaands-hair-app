using HauseOfH.Views;
using Microsoft.Extensions.Logging;
using CommunityToolkit.Maui;
using Microsoft.Maui.LifecycleEvents;

using HauseOfH.Service;
using HauseOfH.ViewModel;
#if DEBUG && MAUI_DEVFLOW
using Microsoft.Maui.DevFlow.Agent;
#endif
namespace HauseOfH;

#if IOS
using Plugin.Firebase.Core.Platforms.iOS;
#elif ANDROID
using Plugin.Firebase.Core.Platforms.Android;
#endif

#if ANDROID || IOS
using Plugin.Firebase.CloudMessaging;
using Plugin.LocalNotification;
#endif



public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>().UseMauiCommunityToolkit()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
				fonts.AddFont("OpenSansBold.ttf", "OpenSansBold");
				fonts.AddFont("pops.ttf", "ant");
				fonts.AddFont("pops-m.ttf", "ant-m");
				fonts.AddFont("pops-sm.ttf", "ant-sm");
			});

#if IOS
		//builder.Services.AddSingleton<IAppleSignInService, AppleSignInService>();
			
            builder.Services.AddSingleton<INotificationsService, Platforms.iOS.NotificationsService>();
			builder.Services.AddSingleton<ICalendarService, Platforms.iOS.CalendarService>();
#if !BOOKING_SANDBOX && !DELETION_SANDBOX
			builder.UseLocalNotification(options => options.AddiOS(ios =>
				ios.SetCustomUserNotificationCenterDelegate(new Platforms.iOS.RemoteAndLocalNotificationDelegate())));
#else
			builder.UseLocalNotification();
#endif

#elif ANDROID
            builder.Services.AddSingleton<INotificationsService, Platforms.Android.NotificationsService>();
            builder.Services.AddSingleton<ICalendarService, Platforms.Android.CalendarService>();
			builder.UseLocalNotification();

#elif MACCATALYST
            builder.Services.AddSingleton<INotificationsService, Platforms.MacCatalyst.NotificationsService>();
            builder.Services.AddSingleton<ICalendarService, Platforms.MacCatalyst.CalendarService>();

#endif

		builder.ConfigureLifecycleEvents(events =>
{
#if IOS && !BOOKING_SANDBOX && !DELETION_SANDBOX
        events.AddiOS(iOS => iOS.WillFinishLaunching((_, __) =>
        {
            CrossFirebase.Initialize();
            FirebaseCloudMessagingImplementation.Initialize();
            return false;
        }));
#elif ANDROID
		events.AddAndroid(android => android.OnCreate((activity, _) =>
			CrossFirebase.Initialize(activity)));
#endif
});

		builder.Services.AddSingleton<WebSocketService>();
		builder.Services.AddSingleton<CloudService>();
		builder.Services.AddTransient<BaseVM>();
		builder.Services.AddSingleton<WebSocketService>();
		builder.Services.AddTransient<CalendarViewModel>();
		builder.Services.AddTransient<CalendarPage>();
		builder.Services.AddTransient<HairDoViewModel>();
		builder.Services.AddTransient<HairDoDetailsPage>();
		builder.Services.AddTransient<NewHairDoPage>();
		builder.Services.AddTransient<AppointmentViewModel>();
		builder.Services.AddTransient<NewAppointmentPage>();
		builder.Services.AddTransient<AppointmentTimeViewModel>();
		builder.Services.AddTransient<TimeSlotPage>();
		builder.Services.AddTransient<AppointmentDetails>();
		builder.Services.AddTransient<ChatViewModel>();
		builder.Services.AddTransient<ChatPage>();
		builder.Services.AddSingleton<NestedSettingsPage>();
		builder.Services.AddTransient<UsersPage>();
		builder.Services.AddTransient<MainPage>();
		builder.Services.AddTransient<HairDosPage>();
		



#if DEBUG
		builder.Logging.AddDebug();
#endif

#if DEBUG && MAUI_DEVFLOW && !BOOKING_SANDBOX && !DELETION_SANDBOX
		builder.AddMauiDevFlowAgent();
#endif

		return builder.Build();
	}
}

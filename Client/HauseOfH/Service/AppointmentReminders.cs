using HauseOfH.Model;

namespace HauseOfH.Service;

internal static class AppointmentReminders
{
    internal const string Tag = "hauseofh:appointment:";

    internal static Dictionary<string, DateTime> Upcoming(IEnumerable<Appointment> appointments, DateTime now) =>
        appointments
            .Where(appointment => !string.IsNullOrEmpty(appointment.ID))
            .Select(appointment => (appointment.ID, Time: BusinessTime.ReminderLocalTime(appointment.StartTime)))
            .Where(reminder => reminder.Time > now)
            .OrderBy(reminder => reminder.Time)
            .DistinctBy(reminder => reminder.ID)
            .Take(32)
            .ToDictionary(reminder => Tag + reminder.ID, reminder => reminder.Time, StringComparer.Ordinal);

#if IOS || ANDROID
    private static readonly SemaphoreSlim Gate = new(1);

    internal static async Task SyncAsync(IEnumerable<Appointment> appointments, Func<bool> sessionIsCurrent)
    {
        var desired = Upcoming(appointments, DateTime.Now);
        var notifications = Plugin.LocalNotification.LocalNotificationCenter.Current;
        await Gate.WaitAsync();
        try
        {
            if (!sessionIsCurrent())
                return;
            var pending = await notifications.GetPendingNotificationList();
            if (!sessionIsCurrent())
                return;
            var occupied = pending.Select(item => item.NotificationId).ToHashSet();
            foreach (var item in pending.Where(item => item.ReturningData?.StartsWith(Tag, StringComparison.Ordinal) == true))
            {
                if (desired.TryGetValue(item.ReturningData, out var time) && item.Schedule?.NotifyTime == time)
                    desired.Remove(item.ReturningData);
                else if (!notifications.Cancel(item.NotificationId))
                    throw new InvalidOperationException("The platform did not cancel the outdated appointment reminder.");
            }
            if (desired.Count == 0 || !await notifications.AreNotificationsEnabled())
                return;
            foreach (var (key, time) in desired)
            {
                if (!sessionIsCurrent())
                    return;
                if (time <= DateTime.Now)
                    continue;
                int id;
                do { id = Random.Shared.Next(1, int.MaxValue); } while (!occupied.Add(id));
                if (!await notifications.Show(new Plugin.LocalNotification.NotificationRequest
                {
                    NotificationId = id,
                    ReturningData = key,
                    Title = "Upcoming appointment",
                    Description = "Your HauseOfH appointment is in two days.",
                    Schedule = new Plugin.LocalNotification.NotificationRequestSchedule { NotifyTime = time }
                }))
                    throw new InvalidOperationException("The platform did not schedule the appointment reminder.");
            }
        }
        finally
        {
            Gate.Release();
        }
    }
#endif
}

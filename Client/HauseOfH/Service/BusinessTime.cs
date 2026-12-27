namespace HauseOfH.Service;

internal static class BusinessTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    internal static DateTime Today => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone).Date;

    internal static DateTime FromUnixSeconds(long timestamp) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(timestamp), Zone).DateTime;

    internal static long ToUnixSeconds(DateTime wallTime)
    {
        wallTime = DateTime.SpecifyKind(wallTime, DateTimeKind.Unspecified);
        if (Zone.IsInvalidTime(wallTime) || Zone.IsAmbiguousTime(wallTime))
            throw new ArgumentException("The selected London time is invalid or ambiguous because of a clock change.", nameof(wallTime));
        DateTime utc = TimeZoneInfo.ConvertTimeToUtc(wallTime, Zone);
        return new DateTimeOffset(utc).ToUnixTimeSeconds();
    }

    internal static long StartOfTodayUnixSeconds() => ToUnixSeconds(Today);

    internal static DateTime ReminderLocalTime(long appointmentTimestamp) =>
        DateTimeOffset.FromUnixTimeSeconds(appointmentTimestamp).AddDays(-2).LocalDateTime;
}

using HauseOfH.Service;
using HauseOfH.Model;

CheckTime(new DateTime(2026, 1, 15, 10, 0, 0), "2026-01-15T10:00:00Z");
CheckTime(new DateTime(2026, 7, 15, 10, 0, 0), "2026-07-15T09:00:00Z");
CheckTime(new DateTime(2026, 7, 15, 10, 0, 0, DateTimeKind.Local), "2026-07-15T09:00:00Z");

DateTime springDay = new(2026, 3, 29);
DateTime autumnDay = new(2026, 10, 25);
Check(BusinessTime.ToUnixSeconds(springDay.AddDays(1)) - BusinessTime.ToUnixSeconds(springDay) == 23 * 3600,
    "Spring availability does not span the correct London day");
Check(BusinessTime.ToUnixSeconds(autumnDay.AddDays(1)) - BusinessTime.ToUnixSeconds(autumnDay) == 25 * 3600,
    "Autumn availability does not span the correct London day");
ExpectClockChange(new DateTime(2026, 3, 29, 1, 30, 0));
ExpectClockChange(new DateTime(2026, 10, 25, 1, 30, 0));
long appointment = DateTimeOffset.Parse("2026-03-30T09:00:00Z").ToUnixTimeSeconds();
DateTime reminder = BusinessTime.ReminderLocalTime(appointment);
Check(new DateTimeOffset(reminder).ToUnixTimeSeconds() == appointment - 48 * 3600,
    "The reminder did not preserve the intended instant in the device time zone");
var planned = AppointmentReminders.Upcoming([
    new Appointment { ID = "due", StartTime = appointment },
    new Appointment { ID = "later", StartTime = appointment + 3600 },
    new Appointment { ID = "later", StartTime = appointment + 7200 },
    new Appointment { ID = "", StartTime = appointment + 3600 }
], reminder);
Check(planned.Count == 1 && planned.TryGetValue(AppointmentReminders.Tag + "later", out var next) &&
    new DateTimeOffset(next).ToUnixTimeSeconds() == appointment - 47 * 3600,
    "Only the future, identified appointment should have one reminder at the correct instant");
Console.WriteLine("London appointment-time regressions passed");

static void CheckTime(DateTime wallTime, string expectedUtc)
{
    long expected = DateTimeOffset.Parse(expectedUtc).ToUnixTimeSeconds();
    long actual = BusinessTime.ToUnixSeconds(wallTime);
    Check(actual == expected, "A London appointment was converted using the device time zone");
    Check(BusinessTime.FromUnixSeconds(actual) == DateTime.SpecifyKind(wallTime, DateTimeKind.Unspecified),
        "London appointment display did not round-trip");
}

static void ExpectClockChange(DateTime wallTime)
{
    try { BusinessTime.ToUnixSeconds(wallTime); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException("An invalid or ambiguous London time was accepted");
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

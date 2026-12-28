namespace HauseOfH.Model;

internal enum AppointmentEmptyKind
{
    Upcoming,
    Past,
    Refunds
}

internal static class AppointmentEmptyMessage
{
    internal static string Format(AppointmentEmptyKind kind, string? username, bool canView)
    {
        if (!canView)
            return "Sign in to view your appointments.";

        string name = string.IsNullOrWhiteSpace(username) ? string.Empty : $"Hey, {username.Trim()}! ";
        return kind switch
        {
            AppointmentEmptyKind.Past => name + "You have no past appointments.",
            AppointmentEmptyKind.Refunds => name + "You have no pending refund requests.",
            _ => name + "You have no upcoming appointments."
        };
    }
}

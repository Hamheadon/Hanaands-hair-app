using System.Text.Json;
using HauseOfH.Views;

namespace HauseOfH.Service;

internal sealed record NotificationDestination(string Route, string? Parameter = null, string? Id = null)
{
    internal static NotificationDestination? Parse(string route, string? payload)
    {
        if (route == "//Feed")
            return new(route);

        string? parameter = route switch
        {
            nameof(ChatPage) => "chatId",
            nameof(AppointmentDetails) => "AppointmentID",
            _ => null
        };
        if (parameter is null)
            return null;

        using var data = JsonDocument.Parse(payload ?? "{}");
        if (data.RootElement.ValueKind != JsonValueKind.Object ||
            !data.RootElement.TryGetProperty(parameter, out var value) ||
            value.ValueKind != JsonValueKind.String || value.GetString() is not { } id || string.IsNullOrWhiteSpace(id) ||
            id.Any(c => char.IsControl(c) || ".#$[]/\\".Contains(c)))
            throw new FormatException("Invalid notification destination ID.");
        return new(route, parameter, id);
    }
}

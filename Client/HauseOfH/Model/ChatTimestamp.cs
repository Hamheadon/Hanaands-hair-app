using System.Globalization;

namespace HauseOfH.Model;

internal static class ChatTimestamp
{
    internal static string Format(DateTime messageTime, DateTime today, CultureInfo culture)
    {
        int daysAgo = (today.Date - messageTime.Date).Days;
        return daysAgo switch
        {
            0 => messageTime.ToString("HH:mm", culture),
            1 => "Yesterday",
            _ => messageTime.ToString("d", culture),
        };
    }
}

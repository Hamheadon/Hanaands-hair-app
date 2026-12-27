using System;

namespace HauseOfH.Converters;

public class LongToFullDateConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        if (value is long timestamp)
        {
            // For Unix timestamp (seconds)
            var dateTime = DateTimeOffset.FromUnixTimeSeconds(timestamp).DateTime;

            // Format: "dd/MM/yy at HH:mm"
            return dateTime.ToString("dd/MM/yy 'at' HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }
        return string.Empty;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

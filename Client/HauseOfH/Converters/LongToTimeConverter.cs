using System;
using System.Globalization;
using HauseOfH.Model;
using HauseOfH.Service;
namespace HauseOfH.Converters;

public class LongToTimeConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is long timestamp)
        {
            if (parameter is "ChatList")
                return timestamp is > 0 and <= 253402300799
                    ? ChatTimestamp.Format(DateTimeOffset.FromUnixTimeSeconds(timestamp).LocalDateTime, DateTime.Today, culture)
                    : string.Empty;

            // For Unix timestamp (seconds)
            var dateTime = ExtraFuncs.FromUnixTimestamp(timestamp);

            // OR for milliseconds timestamp:
            // var dateTime = DateTimeOffset.FromUnixTimeMilliseconds(timestamp).DateTime;

            return dateTime.ToString("HH:mm", CultureInfo.InvariantCulture); // 24-hour format
            // return dateTime.ToString("hh:mm tt"); // 12-hour format with AM/PM
        }
        return string.Empty;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
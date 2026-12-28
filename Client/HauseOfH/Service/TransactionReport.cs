using System.Globalization;

namespace HauseOfH.Service;

internal static class TransactionReport
{
    internal static bool TryParseRange(string? startText, string? endText,
        out DateOnly start, out DateOnly end)
    {
        start = default;
        end = default;
        if (!DateOnly.TryParseExact(startText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out start) ||
            !DateOnly.TryParseExact(endText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out end))
            return false;
        return start <= end && end.DayNumber - start.DayNumber <= 366;
    }

    internal static string FileName(DateOnly start, DateOnly end) =>
        $"hauseofh-transactions-{start:yyyy-MM-dd}-{end:yyyy-MM-dd}.csv";
}

using HauseOfH.Service;

Check(TransactionReport.TryParseRange("2026-01-01", "2026-01-31",
    out DateOnly start, out DateOnly end) &&
    start == new DateOnly(2026, 1, 1) && end == new DateOnly(2026, 1, 31),
    "Valid transaction report range was rejected");
Check(!TransactionReport.TryParseRange("2026-02-01", "2026-01-31",
    out _, out _), "Reversed transaction report range was accepted");
Check(!TransactionReport.TryParseRange("2025-01-01", "2026-01-31",
    out _, out _), "Oversized transaction report range was accepted");
Check(TransactionReport.FileName(start, end) ==
    "hauseofh-transactions-2026-01-01-2026-01-31.csv",
    "Transaction report filename did not use the requested range");
Console.WriteLine("Transaction report range regressions passed");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

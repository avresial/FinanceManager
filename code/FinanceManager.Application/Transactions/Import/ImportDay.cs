namespace FinanceManager.Application.Transactions.Import;

// Imports group rows by UTC calendar day; these are that day's inclusive bounds for owner range queries.
internal static class ImportDay
{
    public static DateTime Start(DateTime day) => DateTime.SpecifyKind(day.Date, DateTimeKind.Utc);

    public static DateTime End(DateTime day) => Start(day).AddDays(1).AddTicks(-1);
}
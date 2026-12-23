using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Domain.Dashboard.Dtos;

public record TransactionLogQuery(
    DateTime Start, DateTime End, int PageSize = 25, TransactionLogCursor? Cursor = null,
    IReadOnlyList<TransactionKind>? Kinds = null, IReadOnlyList<string>? Currencies = null, string? Search = null,
    TransactionFlow? Direction = null, IReadOnlyList<string>? Labels = null)
{
    /// <summary>The most label names one query may filter by.</summary>
    public const int MaxLabels = 100;

    /// <summary>
    /// True to attach the balance after each cash row and the position after each bond row. Only the transaction rows show them, so other
    /// callers (the MCP tools, which scan many pages) leave it off and skip the extra ledger reads.
    /// </summary>
    public bool IncludeRunningTotals { get; init; }

    /// <summary>
    /// The newest <paramref name="count"/> transactions whatever their date, future-dated ones included. Every reader takes its rows
    /// newest first from an index, so the open range does not read the whole history.
    /// </summary>
    public static TransactionLogQuery Latest(int count) =>
        new(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc), count);

    public static DateTime AsUtc(DateTime date) => date.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(date, DateTimeKind.Utc)
        : date.ToUniversalTime();
}
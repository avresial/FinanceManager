namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// Daily values of the selected transaction types, all in <paramref name="Currency"/>.
/// </summary>
/// <param name="Currency">The only currency of the values, otherwise the owner's main currency.</param>
/// <param name="ConvertedCurrencies">The currencies converted to <paramref name="Currency"/> at each day's rate. Empty when the amounts are original.</param>
/// <param name="Kinds">The selected types held in the range. Dividends count as investments.</param>
/// <param name="Opening">The end of the day before the range, which every change is measured from. Null only when the range starts after today.</param>
/// <param name="Points">Every day from the range start to its end, or to today when it ends later.</param>
public sealed record TransactionDailyValuesDto(string Currency, List<string> ConvertedCurrencies, List<TransactionKindDto> Kinds,
    TransactionDailyValuePointDto? Opening, List<TransactionDailyValuePointDto> Points)
{
    /// <summary>Currencies left out on at least one day because no rate was known by then.</summary>
    public List<string> MissingCurrencies { get; init; } = [];

    /// <summary>Holdings left out on at least one day because they had neither a price nor a known purchase cost.</summary>
    public List<TransactionMissingHoldingDto> MissingHoldings { get; init; } = [];

    /// <summary>The benchmark's name, when investments are the only selected type.</summary>
    public string? BenchmarkName { get; init; }

    /// <summary>Why the points have no benchmark, when it could not be calculated.</summary>
    public string? BenchmarkUnavailable { get; init; }
}
namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// The values at the end of one day. A part is zero when nothing of it was held (or its type is not selected) and null when something was
/// held but none of it could be valued. <paramref name="CashOwed"/> sums the currencies below zero, so it is zero or negative.
/// </summary>
public sealed record TransactionDailyValuePointDto(DateTime Date, decimal? Cash, decimal? CashOwed, decimal? Bonds, decimal? Investments)
{
    /// <summary>The sum of the known parts. Null when something is unknown and nothing else has a value, which a zero would hide.</summary>
    public decimal? Total
    {
        get
        {
            decimal?[] parts = [Cash, CashOwed, Bonds, Investments];
            return parts.Contains(null) && parts.All(part => part is null or 0m) ? null : parts.Sum();
        }
    }

    /// <summary>True when a holding or currency is left out of this day.</summary>
    public bool IsPartial { get; init; }

    /// <summary>The purchase cost of what is held. Only when bonds or investments are the only selected type.</summary>
    public decimal? Capital { get; init; }

    /// <summary>Only when investments are the only selected type.</summary>
    public decimal? Benchmark { get; init; }
}
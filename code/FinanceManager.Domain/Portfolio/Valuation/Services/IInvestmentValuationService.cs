using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Domain.Portfolio.Valuation.Services;

/// <summary>
/// Values the owner's pooled investment holdings. Holdings are computed on read from every
/// <see cref="Entities.InvestmentTransaction"/> of the user (linked to an account or not; signed Buy/Sell quantities per
/// <see cref="AssetListing"/>) rather than from a stored running balance, and valued through
/// <see cref="Services.IInvestmentPriceProvider"/> (which already normalises GBX-style quotes and
/// converts to the requested currency).
/// </summary>
public interface IInvestmentValuationService
{
    /// <summary>
    /// Value per <see cref="AssetListing"/> of the owner's pooled holdings (every trade of <paramref name="userId"/>, linked to an account or not)
    /// converted to <paramref name="targetCurrency"/> as of <paramref name="asOf"/>. Closed positions are omitted. An unquoted position contributes its remaining cost basis;
    /// an oversold listing keeps a negative value.
    /// </summary>
    Task<IReadOnlyDictionary<long, decimal>> GetUserValueByListingAsync(int userId, Currency targetCurrency, DateTime asOf, CancellationToken ct = default);

    /// <summary>
    /// Same valuation as <see cref="GetUserValueByListingAsync(int, Currency, DateTime, CancellationToken)"/> for holdings the caller
    /// already read, which avoids reading them a second time.
    /// </summary>
    Task<IReadOnlyList<InvestmentHoldingValue>> GetHoldingValuesAsync(int userId, IReadOnlyList<InvestmentHolding> holdings, Currency targetCurrency, DateTime asOf, CancellationToken ct = default);

    /// <summary>
    /// Same as <see cref="GetHoldingValuesAsync"/>, but a quote that cannot be converted into <paramref name="targetCurrency"/> has no value
    /// instead of the historical USD fallback, so every returned value is denominated in <paramref name="targetCurrency"/>.
    /// </summary>
    Task<IReadOnlyList<InvestmentHoldingValue>> GetHoldingValuesInTargetCurrencyAsync(int userId, IReadOnlyList<InvestmentHolding> holdings, Currency targetCurrency, DateTime asOf, CancellationToken ct = default);

    /// <summary>
    /// Same as the overload above, with the owner's capital-flow inputs up to <paramref name="asOf"/> already read by the caller, so
    /// valuing several currency groups reads the capital history once.
    /// </summary>
    Task<IReadOnlyList<InvestmentHoldingValue>> GetHoldingValuesInTargetCurrencyAsync(int userId, IReadOnlyList<InvestmentHolding> holdings, Currency targetCurrency, DateTime asOf,
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, CancellationToken ct = default);

    /// <summary>
    /// The same pooled valuation as <see cref="GetUserValueByListingAsync"/>, with each listing's display metadata (ticker, exchange) kept next to its value
    /// so callers that name rows read the owner's holdings once.
    /// </summary>
    Task<IReadOnlyList<InvestmentHoldingValue>> GetUserHoldingValuesAsync(int userId, Currency targetCurrency, DateTime asOf, CancellationToken ct = default);

    /// <summary>Daily holdings for balance cards. Convert at the valuation date and report missing rates instead of using a USD fallback.</summary>
    Task<IReadOnlyDictionary<DateTime, TimeSeriesModel>> GetUserBalanceSeriesAsync(int userId, Currency targetCurrency,
        DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken ct = default);

    /// <summary>Daily market values or remaining cost before the first quote, including whether each daily total uses an estimate or leaves out a holding that cannot be converted.</summary>
    Task<IReadOnlyDictionary<DateTime, TimeSeriesModel>> GetUserValuationSeriesAsync(int userId, Currency targetCurrency, DateTime start, DateTime end, CancellationToken ct = default);

    /// <summary>
    /// Daily value of the owner's pooled holdings in <paramref name="targetCurrency"/> over [<paramref name="start"/>, <paramref name="end"/>], using each listing’s market price or its remaining cost before the first quote
    /// (holdings are carried forward on days without a trade). A final sale produces an explicit closing zero.
    /// A day with an open, previously quoted holding that cannot be valued is omitted.
    /// Empty when the owner has no holding or trade in the window.
    /// </summary>
    Task<IReadOnlyDictionary<DateTime, decimal>> GetUserValueSeriesAsync(int userId, Currency targetCurrency, DateTime start, DateTime end, CancellationToken ct = default);

    /// <summary>Same as the overload above, for the given listings only.</summary>
    Task<IReadOnlyDictionary<DateTime, decimal>> GetUserValueSeriesAsync(int userId, Currency targetCurrency, DateTime start, DateTime end,
        IReadOnlySet<long> listingIds, CancellationToken ct);

    /// <summary>
    /// One row per day and open listing of <paramref name="listingIds"/>: the market value, not converted, in the quote's currency, or before
    /// the first quote the remaining purchase cost in <paramref name="costCurrency"/>, converted at the trade-date rates like the capital series.
    /// </summary>
    Task<IReadOnlyList<InvestmentDayValue>> GetDailyValuesAsync(int userId, Currency costCurrency, DateTime start, DateTime end,
        IReadOnlySet<long> listingIds, CancellationToken ct = default);
}
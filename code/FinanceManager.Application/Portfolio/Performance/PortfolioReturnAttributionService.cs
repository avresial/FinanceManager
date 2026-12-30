using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.Portfolio.Performance;

/// <summary>
/// Attributes the selected portfolio value change without overlapping components. Buy and sell
/// rows are the current investment model's external cash-impact representation established by #729;
/// known transaction fees are separated, and the remaining market/valuation effect is calculated as
/// the reconciliation residual after currency translation. Each investment and bond is attributed on its
/// own and the totals are their sums; prices, rates and names are loaded once for all of them.
/// </summary>
public class PortfolioReturnAttributionService(
    IBondTransactionReader bondTransactionReader,
    IInvestmentTransactionRepository investmentTransactionRepository,
    IInvestmentPriceProvider investmentPriceProvider,
    IAssetListingRepository assetListingRepository,
    BondDashboardContext bondDashboardContext,
    ICurrencyExchangeService currencyExchangeService) : IPortfolioReturnAttributionService
{
    public async Task<PortfolioReturnAttributionResult> GetAsync(
        int userId,
        Currency currency,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default)
    {
        var startDate = start.Date;
        var endDate = (end > DateTime.UtcNow ? DateTime.UtcNow : end).Date;
        // Guest users have negative ids; only the unset id 0 is invalid.
        if (userId == 0 || start == default || end == default || endDate < startDate)
            return PortfolioReturnAttributionResult.InsufficientData(startDate, endDate);

        var bonds = await PortfolioBondInputs.LoadAsync(
            bondTransactionReader, bondDashboardContext, userId, startDate, endDate, cancellationToken);
        var result = await CalculateAsync(userId, currency, startDate, endDate, bonds, cancellationToken);
        return bonds.MissingBonds.Count == 0 ? result : result with { MissingBonds = bonds.MissingBonds };
    }

    private async Task<PortfolioReturnAttributionResult> CalculateAsync(int userId, Currency currency, DateTime startDate,
        DateTime endDate, PortfolioBondInputs bonds, CancellationToken cancellationToken)
    {
        var transactionFlows = await investmentTransactionRepository.GetCapitalFlowInputsByUser(
            userId,
            DateOnly.FromDateTime(endDate),
            cancellationToken);
        if (transactionFlows.Count == 0 && bonds.MissingBonds.Count > 0 && bonds.IsEmpty)
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);
        if (transactionFlows.Count == 0 && bonds.IsEmpty)
            return PortfolioReturnAttributionResult.InsufficientData(startDate, endDate);

        if (!TryBuildListingCurrencies(transactionFlows, out var listingCurrencies))
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        if (!bonds.HasAllDetails)
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        if (!bonds.TryGetWithdrawalProceeds(out var withdrawalProceeds))
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        var ledger = PortfolioPeriodLedger.Build(transactionFlows, bonds.Range.Points, bonds.Details, withdrawalProceeds, startDate, endDate);
        var ratesByCurrency = await PortfolioRates.LoadAsync(
            currencyExchangeService,
            listingCurrencies.Values
                .Concat(bonds.Details.Values.Select(details => PortfolioRates.NormalizeCurrency(details.Currency.ShortName))),
            currency,
            startDate,
            endDate,
            cancellationToken);

        if (!TryConvertFlows(ledger.Movements, currency, ratesByCurrency, out var cashMovements, out var fees))
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        var openingHoldings = startDate == DateTime.MinValue.Date
            ? new Dictionary<long, decimal>()
            : await PortfolioHoldings.LoadAsync(
                investmentTransactionRepository, userId, DateOnly.FromDateTime(startDate).AddDays(-1), cancellationToken);
        var endingHoldings = await PortfolioHoldings.LoadAsync(
            investmentTransactionRepository, userId, DateOnly.FromDateTime(endDate), cancellationToken);

        var prices = new PortfolioPriceCache(investmentPriceProvider, currency);
        await prices.PreloadAsync(
            [
                .. openingHoldings.Where(holding => holding.Value != 0m).Select(holding => (holding.Key, startDate)),
                .. endingHoldings.Where(holding => holding.Value != 0m).Select(holding => (holding.Key, endDate)),
                .. PortfolioFxEffectCalculator
                    .GetInvestmentIntervals(ledger.QuantityChanges, openingHoldings, listingCurrencies, currency, startDate, endDate)
                    .Select(interval => (interval.ListingId, interval.End.Date)),
            ],
            cancellationToken);
        var (openingStockValues, openingStockComplete) = await prices.GetHoldingValuesAsync(openingHoldings, startDate, cancellationToken);
        var (endingStockValues, endingStockComplete) = await prices.GetHoldingValuesAsync(endingHoldings, endDate, cancellationToken);
        if (!openingStockComplete || !endingStockComplete)
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        var (investmentFxEffects, investmentFxComplete) = await PortfolioFxEffectCalculator.GetInvestmentEffectsAsync(
            ledger.QuantityChanges,
            openingHoldings,
            listingCurrencies,
            startDate,
            endDate,
            ratesByCurrency,
            prices,
            cancellationToken);
        if (!investmentFxComplete)
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        if (!bonds.TryGetValues(bonds.Range.Opening, ratesByCurrency, currency, DateOnly.FromDateTime(startDate), out var openingBondValues)
            || !bonds.TryGetValues(bonds.EndingPositions, ratesByCurrency, currency, DateOnly.FromDateTime(endDate), out var endingBondValues))
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        if (!PortfolioFxEffectCalculator.TryGetBondEffects(
                bonds,
                currency,
                startDate,
                endDate,
                ratesByCurrency,
                out var bondFxEffects))
            return PortfolioReturnAttributionResult.Unavailable(startDate, endDate);

        var investments = new Components(openingStockValues, endingStockValues, cashMovements.Investments, fees, investmentFxEffects);
        var assets = (await assetListingRepository.GetByIds(investments.Ids, cancellationToken)).ToDictionary(listing => listing.Id, listing => listing.Asset);
        var bondComponents = new Components(openingBondValues, endingBondValues, cashMovements.Bonds, new Dictionary<long, decimal>(), bondFxEffects);

        return PortfolioReturnAttributionResult.Available(
            [
                .. investments.Ids
                    .GroupBy(listingId => assets[listingId].Id)
                    .Select(asset => investments.ToRow(asset.Key, false, assets[asset.First()].Name, [.. asset])),
                .. bondComponents.Ids.Select(id => bondComponents.ToRow(id, true, bonds.Details[(int)id].Name, [id])),
            ],
            startDate,
            endDate);
    }

    private static bool TryBuildListingCurrencies(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> transactionFlows,
        out Dictionary<long, string> listingCurrencies)
    {
        listingCurrencies = new Dictionary<long, string>();
        foreach (var flow in transactionFlows)
        {
            if (flow.Quantity <= 0m || flow.UnitPrice < 0m || flow.Type is not (InvestmentTransactionType.Buy or InvestmentTransactionType.Sell))
                continue;

            var sourceCurrency = PortfolioRates.NormalizeCurrency(flow.Currency);
            if (string.IsNullOrWhiteSpace(sourceCurrency))
                return false;

            if (listingCurrencies.TryGetValue(flow.AssetListingId, out var existingCurrency)
                && !string.Equals(existingCurrency, sourceCurrency, StringComparison.OrdinalIgnoreCase))
                return false;

            listingCurrencies[flow.AssetListingId] = sourceCurrency;
        }

        return true;
    }

    private static bool TryConvertFlows(
        IEnumerable<PortfolioMovement> movements,
        Currency targetCurrency,
        IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> ratesByCurrency,
        out (Dictionary<long, decimal> Investments, Dictionary<long, decimal> Bonds) cashMovements,
        out Dictionary<long, decimal> fees)
    {
        cashMovements = ([], []);
        fees = [];
        foreach (var flow in movements)
        {
            var signedAmount = flow.Kind is PortfolioMovementKind.Sale or PortfolioMovementKind.BondWithdrawal or PortfolioMovementKind.Fee
                ? -flow.Amount : flow.Amount;
            if (!TryConvert(signedAmount, flow.Currency, flow.Date, targetCurrency, ratesByCurrency, out var converted))
                return false;

            var amounts = flow.Kind switch
            {
                PortfolioMovementKind.Fee or PortfolioMovementKind.FeeRebate => fees,
                PortfolioMovementKind.BondContribution or PortfolioMovementKind.BondWithdrawal => cashMovements.Bonds,
                _ => cashMovements.Investments,
            };
            amounts[flow.InstrumentId] = amounts.GetValueOrDefault(flow.InstrumentId) + converted;
        }

        return true;
    }

    private static bool TryConvert(
        decimal amount,
        string sourceCurrency,
        DateTime date,
        Currency targetCurrency,
        IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> ratesByCurrency,
        out decimal converted)
    {
        if (amount == 0m || string.Equals(sourceCurrency, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase))
        {
            converted = amount;
            return true;
        }

        if (ratesByCurrency.TryGetValue(sourceCurrency, out var rates)
            && CurrencyRateSeries.TryGet(rates, date, out var rate)
            && rate > 0m)
        {
            converted = amount * rate;
            return true;
        }

        converted = 0m;
        return false;
    }

    /// <summary>The converted amounts of one kind of instrument, keyed by listing or bond id.</summary>
    private sealed record Components(
        IReadOnlyDictionary<long, decimal> OpeningValues,
        IReadOnlyDictionary<long, decimal> EndingValues,
        IReadOnlyDictionary<long, decimal> CashMovements,
        IReadOnlyDictionary<long, decimal> Fees,
        IReadOnlyDictionary<long, decimal> FxEffects)
    {
        public long[] Ids { get; } =
            [.. OpeningValues.Keys.Union(EndingValues.Keys).Union(CashMovements.Keys).Union(Fees.Keys).Union(FxEffects.Keys)];

        public PortfolioReturnAttributionRow ToRow(long id, bool isBond, string name, IReadOnlyList<long> sourceIds)
        {
            var cashMovement = Sum(CashMovements);
            var fees = Sum(Fees);
            var fxEffect = Sum(FxEffects);
            var marketEffect = Sum(EndingValues) - Sum(OpeningValues) - cashMovement - fees - fxEffect;
            return new(id, isBond, name, cashMovement, marketEffect, fees, fxEffect);

            decimal Sum(IReadOnlyDictionary<long, decimal> amounts) => sourceIds.Sum(sourceId => amounts.GetValueOrDefault(sourceId));
        }
    }
}
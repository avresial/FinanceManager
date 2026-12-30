using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Portfolio.Performance;

/// <summary>
/// Builds daily portfolio valuation periods for the time-weighted return calculation. The current
/// investment model represents external investment cash impact with Buy/Sell rows (the semantics
/// established by #729); bond ValueChange rows provide the equivalent unit movement. Flows count at the
/// start of their day, except bond withdrawals: they pay that day's accrued value, so they count at its
/// end, which also keeps a full redemption measurable.
/// </summary>
public class PortfolioTimeWeightedReturnService(
    IBondTransactionReader bondTransactionReader,
    IInvestmentTransactionRepository investmentTransactionRepository,
    IInvestmentPriceProvider investmentPriceProvider,
    BondDashboardContext bondDashboardContext,
    ICurrencyExchangeService currencyExchangeService) : ITimeWeightedReturnService
{
    public async Task<TimeWeightedReturnResult> GetAsync(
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
            return Result(null, TimeWeightedReturnStatus.InsufficientData, startDate, endDate);

        var bonds = await PortfolioBondInputs.LoadAsync(
            bondTransactionReader, bondDashboardContext, userId, startDate, endDate, cancellationToken);
        var result = await CalculateAsync(userId, currency, startDate, endDate, bonds, cancellationToken);
        return bonds.MissingBonds.Count == 0 ? result : result with { MissingBonds = bonds.MissingBonds };
    }

    private async Task<TimeWeightedReturnResult> CalculateAsync(int userId, Currency currency, DateTime startDate,
        DateTime endDate, PortfolioBondInputs bonds, CancellationToken cancellationToken)
    {
        var transactionFlows = await investmentTransactionRepository.GetCapitalFlowInputsByUser(
            userId,
            DateOnly.FromDateTime(endDate),
            cancellationToken);
        if (transactionFlows.Count == 0 && bonds.MissingBonds.Count > 0 && bonds.IsEmpty)
            return Result(null, TimeWeightedReturnStatus.Unavailable, startDate, endDate);
        if (transactionFlows.Count == 0 && bonds.IsEmpty)
            return Result(null, TimeWeightedReturnStatus.InsufficientData, startDate, endDate);

        if (!bonds.HasAllDetails)
            return Result(null, TimeWeightedReturnStatus.Unavailable, startDate, endDate);

        var valuationInputs = await investmentTransactionRepository.GetValuationInputsByUser(
            userId,
            DateOnly.FromDateTime(startDate),
            DateOnly.FromDateTime(endDate),
            cancellationToken);

        if (!bonds.TryGetWithdrawalProceeds(out var withdrawalProceeds))
            return Result(null, TimeWeightedReturnStatus.Unavailable, startDate, endDate);

        var pendingFlows = BuildPendingFlows(transactionFlows, bonds.Range.Points, bonds.Details, withdrawalProceeds, startDate, endDate);
        var ratesByCurrency = await PortfolioRates.LoadAsync(
            currencyExchangeService,
            pendingFlows.Select(flow => flow.Currency).Concat(bonds.Details.Values.Select(details => PortfolioRates.NormalizeCurrency(details.Currency.ShortName))),
            currency,
            startDate,
            endDate,
            cancellationToken);
        if (!TryConvertFlows(pendingFlows, currency, ratesByCurrency, out var externalFlowsByDate, out var bondWithdrawalsByDate))
            return Result(null, TimeWeightedReturnStatus.Unavailable, startDate, endDate);

        try
        {
            var investmentValues = await PortfolioDailyValuation.BuildInvestmentValuesAsync(
                investmentPriceProvider,
                valuationInputs,
                currency,
                startDate,
                endDate,
                cancellationToken);
            if (!investmentValues.Complete)
                return Result(null, TimeWeightedReturnStatus.Unavailable, startDate, endDate);

            var bondValues = PortfolioDailyValuation.BuildBondValues(
                bonds,
                ratesByCurrency,
                currency,
                startDate,
                endDate);
            if (!bondValues.Complete)
                return Result(null, TimeWeightedReturnStatus.Unavailable, startDate, endDate);

            var periods = BuildPeriods(
                investmentValues,
                bondValues,
                externalFlowsByDate,
                bondWithdrawalsByDate,
                startDate,
                endDate);
            return TimeWeightedReturnCalculator.Calculate(periods, startDate, endDate);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return Result(null, TimeWeightedReturnStatus.Unavailable, startDate, endDate);
        }
    }

    private static List<TimeWeightedReturnPeriod> BuildPeriods(
        PortfolioValuationSeries investmentValues,
        PortfolioValuationSeries bondValues,
        IReadOnlyDictionary<DateTime, decimal> externalFlowsByDate,
        IReadOnlyDictionary<DateTime, decimal> bondWithdrawalsByDate,
        DateTime startDate,
        DateTime endDate)
    {
        List<TimeWeightedReturnPeriod> periods = [];
        var startingValue = investmentValues.OpeningValue + bondValues.OpeningValue;

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            var endingValue = investmentValues.Values.GetValueOrDefault(date)
                              + bondValues.Values.GetValueOrDefault(date);
            var externalFlow = externalFlowsByDate.GetValueOrDefault(date);
            var withdrawn = bondWithdrawalsByDate.GetValueOrDefault(date);
            if (startingValue == 0m && externalFlow == 0m && endingValue + withdrawn == 0m)
            {
                startingValue = endingValue;
                continue;
            }

            periods.Add(new(date, startingValue, externalFlow, endingValue + withdrawn));
            startingValue = endingValue;
        }

        return periods;
    }

    private static List<PendingFlow> BuildPendingFlows(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> transactionFlows,
        IReadOnlyList<OwnerLedgerPoint> bondPoints,
        IReadOnlyDictionary<int, BondDetails> bondDetails,
        IReadOnlyDictionary<long, decimal> bondWithdrawalProceeds,
        DateTime startDate,
        DateTime endDate)
    {
        List<PendingFlow> result = [];

        foreach (var flow in transactionFlows)
        {
            var date = flow.TradeDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            if (date < startDate
                || date > endDate
                || flow.Quantity <= 0m
                || flow.UnitPrice < 0m
                || flow.Type is not (InvestmentTransactionType.Buy or InvestmentTransactionType.Sell))
                continue;

            var sourceCurrency = flow.Currency.Trim();
            var isMinorQuote = DefaultCurrency.MinorQuoteUnits.TryGetValue(sourceCurrency, out var majorCurrency);
            var multiplier = isMinorQuote ? 0.01m : 1m;
            var amount = flow.Quantity * flow.UnitPrice * multiplier;
            var fee = flow.Fee ?? 0m;
            amount = flow.Type == InvestmentTransactionType.Buy ? amount + fee : amount - fee;
            if (amount == 0m) continue;

            result.Add(new PendingFlow(
                date,
                flow.Type == InvestmentTransactionType.Buy ? amount : -amount,
                isMinorQuote ? majorCurrency! : sourceCurrency,
                flow.TransactionId));
        }

        foreach (var point in bondPoints)
        {
            var date = point.PostingDate.Date;
            if (date < startDate || date > endDate || point.ValueChange == 0m)
                continue;
            if (!bondDetails.TryGetValue(point.PartitionId, out var details))
                throw new InvalidOperationException($"Bond valuation requires details for bond id {point.PartitionId}.");

            var isWithdrawal = point.ValueChange < 0m;
            result.Add(new PendingFlow(
                DateTime.SpecifyKind(date, DateTimeKind.Utc),
                isWithdrawal ? bondWithdrawalProceeds[point.EntryId] : point.ValueChange * details.UnitValue,
                details.Currency.ShortName,
                point.EntryId,
                isWithdrawal));
        }

        return result;
    }

    private static bool TryConvertFlows(
        IEnumerable<PendingFlow> pendingFlows,
        Currency targetCurrency,
        IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> ratesByCurrency,
        out Dictionary<DateTime, decimal> externalFlowsByDate,
        out Dictionary<DateTime, decimal> bondWithdrawalsByDate)
    {
        externalFlowsByDate = [];
        bondWithdrawalsByDate = [];
        foreach (var flow in pendingFlows.OrderBy(x => x.Date).ThenBy(x => x.Sequence))
        {
            if (!PortfolioDailyValuation.TryConvert(flow.Amount, flow.Currency, flow.Date, targetCurrency, ratesByCurrency, out var amount))
            {
                externalFlowsByDate.Clear();
                bondWithdrawalsByDate.Clear();
                return false;
            }

            var flowsByDate = flow.IsBondWithdrawal ? bondWithdrawalsByDate : externalFlowsByDate;
            flowsByDate[flow.Date.Date] = flowsByDate.GetValueOrDefault(flow.Date.Date) + amount;
        }

        return true;
    }

    private static TimeWeightedReturnResult Result(
        decimal? totalReturn,
        TimeWeightedReturnStatus status,
        DateTime startDate,
        DateTime endDate) =>
        new(totalReturn, status, startDate, endDate);

    // A bond withdrawal's amount is the positive payout; every other flow is signed, positive into the portfolio.
    private sealed record PendingFlow(DateTime Date, decimal Amount, string Currency, long Sequence, bool IsBondWithdrawal = false);
}
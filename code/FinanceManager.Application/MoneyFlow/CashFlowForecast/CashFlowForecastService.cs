using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.Extensions.Logging;

using ForecastModel = FinanceManager.Domain.MoneyFlow.Entities.CashFlowForecast;

namespace FinanceManager.Application.MoneyFlow.CashFlowForecast;

/// <summary>
/// Builds a deterministic, read-only cash projection from the owner's pooled cash balance and
/// strongly recurring cash movements, each currency converted on its own. No forecast point is persisted as a transaction.
/// </summary>
public sealed class CashFlowForecastService(
    ICashTransactionReader cashTransactionReader,
    IRecurringTransactionDetectorService recurringTransactionDetectorService,
    ICurrencyExchangeService currencyExchangeService,
    IExchangeRateRepository exchangeRateRepository,
    ICurrencyRepository currencyRepository,
    MoneyFlowRateCache rateCache,
    IDateTimeProvider dateTimeProvider,
    ILogger<CashFlowForecastService> logger) : ICashFlowForecastService
{
    private const int _historyDays = 30;

    public async Task<ForecastModel> GetForecast(
        int userId,
        Currency currency,
        int horizonDays,
        CancellationToken cancellationToken = default)
    {
        if (!CashFlowForecastHorizons.IsSupported(horizonDays))
            throw new ArgumentOutOfRangeException(nameof(horizonDays), "The forecast horizon must be 30, 60, or 90 days.");

        // Keep the current partial day: chart bucket dates must not truncate the entry read to midnight.
        var asOf = dateTimeProvider.UtcNow;
        var asOfDate = asOf.Date;
        var historyStart = asOfDate.AddDays(-_historyDays);
        var cashRange = await cashTransactionReader.GetValueRange(userId, historyStart, asOf, cancellationToken);
        HashSet<string> skippedCurrencies = new(StringComparer.OrdinalIgnoreCase);
        var historicalSeries = await BuildHistoricalSeries(cashRange, currency, historyStart, asOfDate, skippedCurrencies);
        var currentBalance = historicalSeries[^1].Value;

        var recurringFlows = await recurringTransactionDetectorService.GetRecurringCashFlows(
            userId,
            asOfDate,
            cancellationToken);
        var expectedTransactions = await BuildExpectedTransactions(
            recurringFlows, currency, historyStart, asOfDate, horizonDays, skippedCurrencies, cancellationToken);
        var forecastSeries = BuildForecastSeries(currentBalance, asOfDate, horizonDays, expectedTransactions);

        return new ForecastModel
        {
            UserId = userId,
            CurrencyId = currency.Id,
            Currency = currency.ShortName,
            AsOfDate = asOfDate,
            HorizonDays = horizonDays,
            HasForecastableActivity = expectedTransactions.Count > 0,
            HistoricalSeries = historicalSeries,
            ForecastSeries = forecastSeries,
            ExpectedTransactions = expectedTransactions,
            SkippedCurrencies = [.. skippedCurrencies.Order(StringComparer.Ordinal)]
        };
    }

    // Each currency's day-end balance at that day's rate, converted by the same code as net worth, so both show the same cash.
    private async Task<List<TimeSeriesModel>> BuildHistoricalSeries(
        OwnerLedgerRange cashRange,
        Currency currency,
        DateTime start,
        DateTime end,
        HashSet<string> skippedCurrencies)
    {
        var walk = new OwnerLedgerWalk(cashRange);
        var currencies = await HeldBalanceAmounts.ResolveCurrenciesAsync(walk.PartitionIds, currencyRepository, logger);
        List<MoneyFlowAmount> amounts = [];
        List<DateTime> days = [];
        foreach (var (day, positions) in walk.EachDayEnd(start, end))
        {
            days.Add(day);
            HeldBalanceAmounts.AddCash(amounts, day, positions, currencies);
        }

        var converted = await MoneyFlowConversion.SumByDayAsync(amounts, currency, start, end, rateCache, logger, skippedCurrencies);
        return [.. days.Select(day => new TimeSeriesModel(day, Math.Round(converted.GetValueOrDefault(day), 2)))];
    }

    private async Task<List<CashFlowForecastTransaction>> BuildExpectedTransactions(
        IEnumerable<RecurringCashFlow> recurringFlows,
        Currency currency,
        DateTime rateStart,
        DateTime asOfDate,
        int horizonDays,
        HashSet<string> skippedCurrencies,
        CancellationToken cancellationToken)
    {
        var endDate = asOfDate.AddDays(horizonDays);
        // Only payments the forecast would show, so nothing else asks for a rate or is named as left out. A currency whose
        // balance is already left out stays out completely, so a payment never draws on a balance that is not there.
        var dueFlows = recurringFlows
            .Where(flow => !flow.IsMuted && !flow.IsCancelled)
            .Where(flow => flow.NextExpectedDate.Date > asOfDate && flow.NextExpectedDate.Date <= endDate)
            .Where(flow => !skippedCurrencies.Contains(flow.Currency))
            .ToList();
        // Future rates are unknowable, so every expected payment uses the latest known one.
        var rates = await RecurringAmountConverter.GetLatestRatesAsync(
            dueFlows.Select(flow => flow.Currency), currency, rateStart, asOfDate, currencyExchangeService, exchangeRateRepository, cancellationToken);
        var result = new List<CashFlowForecastTransaction>();

        foreach (var flow in dueFlows)
        {
            if (!rates.TryGetValue(flow.Currency, out var rate))
            {
                logger.LogWarning("The cash flow forecast left out a recurring payment in {Currency}: no exchange rate to {Target}.",
                    flow.Currency.Length == 0 ? "an unknown currency" : flow.Currency, currency.ShortName);
                if (flow.Currency.Length > 0) skippedCurrencies.Add(flow.Currency);
                continue;
            }

            var nextDate = flow.NextExpectedDate.Date;
            while (nextDate <= endDate)
            {
                result.Add(new CashFlowForecastTransaction
                {
                    Date = nextDate,
                    Description = flow.Name,
                    Amount = Math.Round(flow.OccurrenceAmount * rate, 2),
                    Cadence = flow.Cadence,
                    PatternId = flow.PatternId
                });

                var followingDate = flow.Cadence.Advance(nextDate);
                if (followingDate <= nextDate)
                    break;
                nextDate = followingDate;
            }
        }

        return result
            .OrderBy(transaction => transaction.Date)
            .ThenBy(transaction => transaction.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<TimeSeriesModel> BuildForecastSeries(
        decimal currentBalance,
        DateTime asOfDate,
        int horizonDays,
        IReadOnlyCollection<CashFlowForecastTransaction> expectedTransactions)
    {
        var changesByDate = expectedTransactions
            .GroupBy(transaction => transaction.Date.Date)
            .ToDictionary(group => group.Key, group => group.Sum(transaction => transaction.Amount));
        var result = new List<TimeSeriesModel>(horizonDays + 1)
        {
            new(asOfDate, Math.Round(currentBalance, 2))
        };
        var balance = currentBalance;

        for (var offset = 1; offset <= horizonDays; offset++)
        {
            var date = asOfDate.AddDays(offset);
            if (changesByDate.TryGetValue(date.Date, out var change))
                balance += change;

            result.Add(new TimeSeriesModel(date, Math.Round(balance, 2)));
        }

        return result;
    }
}
using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using System.Runtime.CompilerServices;
using InvestmentRateResult = FinanceManager.Domain.MoneyFlow.Entities.InvestmentRate;

namespace FinanceManager.Application.MoneyFlow.InvestmentRate;

public class InvestmentRateService(
    ICashTransactionReader cashTransactionReader,
    IFinancialLabelsRepository financialLabelsRepository,
    IInvestmentTransactionRepository investmentTransactionRepository,
    ICurrencyRepository currencyRepository,
    MoneyFlowRateCache rateCache) : IInvestmentRateService
{
    public async IAsyncEnumerable<InvestmentRateResult> GetInvestmentRate(
        int userId, Currency currency, DateTime start, DateTime end,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var rates = await CalculateRates(userId, currency, start, end, monthly: false, cancellationToken);
        if (rates.Length == 0) yield break;

        var rate = rates[0];
        if (rate.Salary == 0 && rate.InvestmentsChange == 0) yield break;

        rate.Start = start;
        rate.End = end;
        yield return rate;
    }

    public async Task<IReadOnlyList<InvestmentRateResult>> GetMonthlyInvestmentRates(
        int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        await CalculateRates(userId, currency, start, end, monthly: true, cancellationToken);

    private async Task<InvestmentRateResult[]> CalculateRates(
        int userId, Currency currency, DateTime start, DateTime end, bool monthly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var period = new RateCalculationPeriod(RateCalculationPeriod.ToUtc(start), RateCalculationPeriod.ToUtc(end));
        if (period.End < period.Start) return [];

        var periods = monthly ? period.SplitByMonth() : [period];
        var buckets = periods.Select(window => new InvestmentRateResult { Start = window.Start, End = window.End }).ToArray();
        var firstMonth = RateCalculationPeriod.MonthIndex(period.Start);

        var salaryIds = await financialLabelsRepository.GetLabels(cancellationToken)
            .Where(label => WellKnownFinancialLabels.IsSalary(label.Name))
            .Select(label => label.Id)
            .ToListAsync(cancellationToken);

        // Only salary received in the period counts. Older ledgers can have duplicate salary labels.
        foreach (var labelId in salaryIds)
        {
            var entries = await cashTransactionReader.GetLabeledEntries(
                userId, period.Start, period.End, endInclusive: true, labelId: labelId, ct: cancellationToken);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (salaryIds.First(id => entry.LabelIds.Contains(id)) != labelId) continue;

                var bucket = buckets[monthly ? RateCalculationPeriod.MonthIndex(entry.PostingDate) - firstMonth : 0];
                bucket.Salary += entry.ValueChange;
            }
        }

        // Trade dates are calendar dates. Legacy callers can supply a local date at any time of day.
        var firstTradeDate = DateOnly.FromDateTime(monthly ? period.Start : start);
        var lastTradeDate = DateOnly.FromDateTime(monthly ? period.End : end);
        var transactions = await investmentTransactionRepository.GetByUser(userId, firstTradeDate, lastTradeDate, cancellationToken);
        Dictionary<string, Currency>? currencies = null;
        Dictionary<string, Dictionary<DateTime, decimal>> ratesByCode = new(StringComparer.OrdinalIgnoreCase);

        foreach (var transaction in transactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var amount = transaction.Quantity * transaction.UnitPrice;
            if (transaction.Type != InvestmentTransactionType.Buy) amount = -amount;
            amount += transaction.Fee ?? 0m;

            var code = transaction.Currency.Trim();
            if (!string.Equals(code, currency.ShortName, StringComparison.OrdinalIgnoreCase))
            {
                if (!ratesByCode.TryGetValue(code, out var rates))
                {
                    currencies ??= await currencyRepository.GetCurrencies(cancellationToken)
                        .ToDictionaryAsync(item => item.ShortName, StringComparer.OrdinalIgnoreCase, cancellationToken);
                    if (!currencies.TryGetValue(code, out var source))
                        source = await currencyRepository.GetOrAdd(code, code, cancellationToken);

                    var fx = monthly ? period : RateCalculationPeriod.Covering([.. transactions
                        .Where(item => string.Equals(item.Currency.Trim(), code, StringComparison.OrdinalIgnoreCase))
                        .Select(item => item.PostingDate)]);
                    rates = await rateCache.GetAsync(source, currency, fx.FxStart, fx.End, cancellationToken, fillBeforeFirstRate: false);
                    ratesByCode.Add(code, rates);
                }

                if (!CurrencyRateSeries.TryGet(rates, transaction.PostingDate, out var rate))
                    throw new InvalidOperationException($"No exchange rate from {code} to {currency.ShortName} on {transaction.TradeDate}.");
                amount *= rate;
            }

            var bucket = buckets[monthly ? RateCalculationPeriod.MonthIndex(transaction.PostingDate) - firstMonth : 0];
            bucket.InvestmentsChange += amount;
        }

        return buckets;
    }
}
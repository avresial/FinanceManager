using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using System.Runtime.CompilerServices;
using SavingsRateResult = FinanceManager.Domain.MoneyFlow.Entities.SavingsRate;

namespace FinanceManager.Application.MoneyFlow.SavingsRate;

public class SavingsRateService(
    ICashTransactionReader cashTransactionReader,
    IFinancialLabelsRepository financialLabelsRepository,
    ICurrencyRepository currencyRepository,
    MoneyFlowRateCache rateCache) : ISavingsRateService
{
    public async IAsyncEnumerable<SavingsRateResult> GetSavingsRate(
        int userId, Currency currency, DateTime start, DateTime end,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var rates = await CalculateRates(userId, currency, start, end, monthly: false, cancellationToken);
        if (rates.Length == 0) yield break;

        var rate = rates[0];
        if (rate.Salary == 0 && rate.Spending == 0 && rate.Invested == 0) yield break;

        rate.Start = start;
        rate.End = end;
        yield return rate;
    }

    public async Task<IReadOnlyList<SavingsRateResult>> GetMonthlySavingsRates(
        int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        await CalculateRates(userId, currency, start, end, monthly: true, cancellationToken);

    private async Task<SavingsRateResult[]> CalculateRates(
        int userId, Currency currency, DateTime start, DateTime end, bool monthly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var period = new RateCalculationPeriod(RateCalculationPeriod.ToUtc(start), RateCalculationPeriod.ToUtc(end));
        if (period.End < period.Start) return [];

        var periods = monthly ? period.SplitByMonth() : [period];
        var buckets = periods.Select(window => new SavingsRateResult { Start = window.Start, End = window.End }).ToArray();
        var firstMonth = RateCalculationPeriod.MonthIndex(period.Start);

        var labels = await financialLabelsRepository.GetLabels(cancellationToken).ToListAsync(cancellationToken);
        var salaryIds = labels.Where(label => WellKnownFinancialLabels.IsSalary(label.Name)).Select(label => label.Id).ToHashSet();
        var labelsById = labels.ToDictionary(label => label.Id);
        var entries = await cashTransactionReader.GetLabeledEntries(
            userId, period.Start, period.End, endInclusive: true, ct: cancellationToken);
        if (entries.Count == 0) return buckets;

        var currencies = await currencyRepository.GetCurrencies(cancellationToken)
            .ToDictionaryAsync(x => x.Id, cancellationToken: cancellationToken);
        Dictionary<int, Dictionary<DateTime, decimal>> ratesByCurrencyId = [];

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isSalary = entry.LabelIds.Any(salaryIds.Contains);
            var isOutflow = entry.ValueChange < 0;
            if (!isSalary && !isOutflow) continue;

            var source = currencies[entry.CurrencyId];
            var amount = entry.ValueChange;
            if (!string.Equals(source.ShortName, currency.ShortName, StringComparison.OrdinalIgnoreCase))
            {
                if (!ratesByCurrencyId.TryGetValue(entry.CurrencyId, out var rates))
                {
                    var fx = monthly ? period : RateCalculationPeriod.Covering([.. entries
                        .Where(item => item.CurrencyId == entry.CurrencyId && (item.ValueChange < 0 || item.LabelIds.Any(salaryIds.Contains)))
                        .Select(item => item.PostingDate)]);
                    rates = await rateCache.GetAsync(source, currency, fx.FxStart, fx.End, cancellationToken, fillBeforeFirstRate: false);
                    ratesByCurrencyId.Add(entry.CurrencyId, rates);
                }

                if (!CurrencyRateSeries.TryGet(rates, entry.PostingDate, out var rate))
                    throw new InvalidOperationException($"No exchange rate from {source.ShortName} to {currency.ShortName} on {entry.PostingDate:d}.");
                amount *= rate;
            }

            var bucket = buckets[monthly ? RateCalculationPeriod.MonthIndex(entry.PostingDate) - firstMonth : 0];
            if (isSalary) bucket.Salary += amount;
            if (!isOutflow) continue;

            var entryLabels = entry.LabelIds.Select(id => labelsById.GetValueOrDefault(id)).OfType<FinancialLabel>();
            if (FinancialLabelClassificationCatalog.ResolveClassification(entryLabels) == FinancialLabelClassificationCatalog.InvestmentValue)
                bucket.Invested += Math.Abs(amount);
            else
                bucket.Spending += Math.Abs(amount);
        }

        return buckets;
    }
}
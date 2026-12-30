using FinanceManager.Application.Dashboard;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;

namespace FinanceManager.Application.MoneyFlow.LabelsValue;

public class LabelsValueService(ICashTransactionReader reader, IFinancialLabelsRepository labels,
    ICurrencyRepository currencies, MoneyFlowRateCache rateCache, ILogger<LabelsValueService> logger) : ILabelsValueService
{
    public Task<List<LabelSpending>> GetLabelsValue(int userId, Currency currency, DateTime end,
        ISet<string> skippedCurrencies, CancellationToken cancellationToken = default) =>
        GetLabelsValue(userId, currency, end, skippedCurrencies, cancellationToken, new DashboardCashReads());

    internal async Task<List<LabelSpending>> GetLabelsValue(int userId, Currency currency, DateTime end,
        ISet<string> skippedCurrencies, CancellationToken cancellationToken, DashboardCashReads cashReads)
    {
        Dictionary<(int? Id, string Name), decimal> totals = [];
        await foreach (var part in Allocate(userId, currency, end, skippedCurrencies, cashReads, cancellationToken))
        {
            var key = (part.LabelId, part.Name);
            totals[key] = totals.GetValueOrDefault(key) + part.Share;
        }

        return [.. totals.Select(x => new LabelSpending(x.Key.Name, x.Value, x.Key.Id))
            .OrderByDescending(x => x.Value).ThenBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.LabelId)];
    }

    public async Task<List<LabelPayment>> GetLabelPayments(int userId, Currency currency, DateTime end,
        int? labelId, CancellationToken cancellationToken = default)
    {
        Dictionary<long, Allocation> shares = [];
        await foreach (var part in Allocate(userId, currency, end, null, new DashboardCashReads(), cancellationToken))
            if (part.LabelId == labelId) shares.Add(part.EntryId, part);

        if (shares.Count == 0) return [];
        var entries = await reader.GetByIds(userId, shares.Keys, cancellationToken);
        return [.. entries.Select(entry => new LabelPayment(entry.PostingDate,
            string.IsNullOrWhiteSpace(entry.Description) ? entry.ContractorDetails ?? "" : entry.Description,
            shares[entry.EntryId].Share, shares[entry.EntryId].Payment))];
    }

    private readonly record struct Allocation(long EntryId, int? LabelId, string Name, decimal Share, decimal Payment);

    private async IAsyncEnumerable<Allocation> Allocate(int userId, Currency currency, DateTime end,
        ISet<string>? skipped, DashboardCashReads cashReads, [EnumeratorCancellation] CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTime.UtcNow;
        end = RateCalculationPeriod.ToUtc(end);
        if (end != UtcDay.EndOf(now)) end = DashboardReadCutoff.Clamp(end, now);
        var period = new RateCalculationPeriod(CalendarMonth.Of(end).Start(), end);
        var entries = await cashReads.GetOutflows(reader, userId, period.Start, end, ct);
        if (entries.Count == 0) yield break;

        var byId = await labels.GetLabels(ct).ToDictionaryAsync(x => x.Id, cancellationToken: ct);
        var sources = await HeldBalanceAmounts.ResolveCurrenciesAsync(entries.Select(x => x.CurrencyId), currencies, logger, ct);
        foreach (var group in entries.GroupBy(x => x.CurrencyId))
        {
            if (!sources.TryGetValue(group.Key, out var source)) continue;

            Dictionary<DateTime, decimal>? rates = null;
            foreach (var entry in group)
            {
                ct.ThrowIfCancellationRequested();
                var assigned = entry.LabelIds.Distinct().Order().Select(id => byId.GetValueOrDefault(id)).OfType<FinancialLabel>().ToArray();
                if (FinancialLabelClassificationCatalog.ResolveClassification(assigned) == FinancialLabelClassificationCatalog.InvestmentValue)
                    continue;

                var amount = -entry.ValueChange;
                if (!source.ShortName.Equals(currency.ShortName, StringComparison.OrdinalIgnoreCase))
                {
                    rates ??= await rateCache.GetAsync(source, currency, period.FxStart, end, ct, fillBeforeFirstRate: false);
                    if (!rates.TryGetValue(entry.PostingDate.Date, out var rate))
                    {
                        skipped?.Add(source.ShortName);
                        continue;
                    }
                    amount *= rate;
                }

                // Round once per payment. Give each leftover cent to a different label, lowest id first.
                var cents = Math.Round(amount * 100m, MidpointRounding.AwayFromZero);
                var count = Math.Max(1, assigned.Length);
                var each = decimal.Floor(cents / count);
                for (var i = 0; i < count; i++)
                {
                    var share = each + (i < cents % count ? 1 : 0);
                    if (share == 0) continue;
                    var label = assigned.ElementAtOrDefault(i);
                    yield return new(entry.EntryId, label?.Id, label?.Name ?? "Unlabelled", share / 100m, cents / 100m);
                }
            }
        }
    }
}
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.MoneyFlow.InvestmentRate;

public sealed class MonthlyInvestingService(
    IInvestmentTransactionRepository trades, IBondTransactionReader bonds, IBondDetailsRepository definitions,
    ICurrencyRepository currencies, MoneyFlowRateCache rates, ILogger<MonthlyInvestingService> logger)
{
    public async Task<MonthlyInvesting> GetAsync(int userId, Currency target, DateTime asOf, CancellationToken ct)
    {
        var start = CalendarMonth.Of(asOf).AddMonths(-11).Start();
        var period = new RateCalculationPeriod(start, asOf);
        var firstMonth = DateOnly.FromDateTime(start);
        var flows = new List<MoneyFlowAmount>();
        var investedBefore = false;
        var byCode = await currencies.GetCurrencies(ct).ToDictionaryAsync(c => c.ShortName, StringComparer.OrdinalIgnoreCase, ct);
        foreach (var trade in await trades.GetCapitalFlowInputsByUser(userId, DateOnly.FromDateTime(asOf), ct))
        {
            if (trade.UnitPrice <= 0 || trade.Quantity == 0) continue;
            if (trade.TradeDate < firstMonth)
            {
                investedBefore = true;
                continue;
            }

            var gross = trade.Quantity * trade.UnitPrice;
            var amount = (trade.Type == InvestmentTransactionType.Buy ? gross : -gross) + (trade.Fee ?? 0);
            var code = trade.Currency.Trim();
            flows.Add(new(trade.TradeDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), amount,
                byCode.GetValueOrDefault(code) ?? new Currency(0, code, code)));
        }

        // Bond units change only on purchase or redemption. Accrued interest is valuation, not new capital.
        var entries = await bonds.GetHistory(userId, new(start, asOf, int.MaxValue, IncludeDetails: false), ct);
        var details = (await definitions.GetByIdsAsync([.. entries.Select(e => e.BondDetailsId).Distinct()], ct))
            .ToDictionary(b => b.Id);
        foreach (var entry in entries)
        {
            if (entry.ValueChange != 0 && details.TryGetValue(entry.BondDetailsId, out var bond))
                flows.Add(new(entry.PostingDate, entry.ValueChange * bond.UnitValue, bond.Currency));
        }

        HashSet<string> skipped = [];
        var daily = await MoneyFlowConversion.SumByDayAsync(flows, target, period.FxStart, asOf, rates, logger, skipped, ct,
            fillBeforeFirstRate: false);
        var amounts = new decimal[12];
        int Index(DateTime day) => RateCalculationPeriod.MonthIndex(day) - RateCalculationPeriod.MonthIndex(start);
        foreach (var (day, amount) in daily) amounts[Index(day)] += amount;

        var count = 0;
        if (daily.Count > 0)
        {
            var first = Index(flows.Min(flow => flow.Date));
            if (first > 0 && !investedBefore)
                investedBefore = (await bonds.GetHistory(userId, new(null, start.AddMicroseconds(-1), 1, IncludeDetails: false), ct)).Count > 0;
            count = investedBefore ? 12 : 12 - first;
        }

        // A flat month with trades is different from a current month still awaiting its first trade.
        var emptyCurrent = !flows.Any(flow => Index(flow.Date) == 11);
        var streak = amounts.Reverse().Skip(emptyCurrent ? 1 : 0).TakeWhile(value => value > 0).Count();
        return new(firstMonth, amounts, count, streak, [.. skipped.Order(StringComparer.Ordinal)]);
    }
}
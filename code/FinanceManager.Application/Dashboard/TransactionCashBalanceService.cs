using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared;

namespace FinanceManager.Application.Dashboard;

public sealed class TransactionCashBalanceService(ICashTransactionReader cash, ICurrencyRepository currencies)
{
    public async Task<TransactionCashBalanceDto> GetAsync(int userId, TransactionLogQuery query, CancellationToken ct)
    {
        var cashCodes = (await cash.GetCurrencies(userId, ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var visible = query.Currencies is { Count: > 0 } selected ? selected : cashCodes.ToArray();
        if (visible.Count == 0) return new([], []);

        var codes = visible.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var catalog = await currencies.GetCurrencies(ct).Where(currency => codes.Contains(currency.ShortName) && cashCodes.Contains(currency.ShortName)).ToListAsync(ct);
        if (catalog.Count == 0) return new([], []);

        var start = TransactionLogQuery.AsUtc(query.Start);
        var end = TransactionLogQuery.AsUtc(query.End);
        var range = await cash.GetValueRange(userId, start, end, ct);
        var ledger = new OwnerLedgerWalk(range);
        var openingByCurrency = range.Opening.ToDictionary(position => position.PartitionId, position => position.Value);
        List<CashBalanceSummaryDto> balances = [];
        foreach (var currency in catalog.OrderBy(currency => currency.ShortName, StringComparer.Ordinal))
        {
            var opening = openingByCurrency.GetValueOrDefault(currency.Id);
            var closing = ledger.PositionAt(currency.Id, end)?.Value ?? 0m;
            var change = closing - opening;
            // Keep the percentage's sign consistent with the direction of change, including debt balances.
            balances.Add(new(currency.ShortName, closing, change, opening == 0 ? null : change / Math.Abs(opening) * 100m));
        }

        List<CashBalancePointDto> series = [];
        if (codes.Count == 1 && catalog is [var single])
        {
            if (start.Date == end.Date)
            {
                var opening = openingByCurrency.GetValueOrDefault(single.Id);
                return new(balances, [new(start, opening), new(end == start ? end.AddTicks(TimeSpan.TicksPerMillisecond) : end, balances[0].Balance)]);
            }

            // Only dates with activity and the two range edges are needed by a step chart.
            // UTC dates keep the plotted result stable when a live range ends later on the same day.
            var days = range.Points.Where(point => point.PartitionId == single.Id).Select(point => point.PostingDate.Date)
                .Append(start.Date).Append(end.Date).Distinct().Order();
            foreach (var day in days)
            {
                var cutoff = day == end.Date ? end : day.AddDays(1).AddTicks(-1);
                series.Add(new(day, ledger.PositionAt(single.Id, cutoff)?.Value ?? 0m));
            }
        }

        return new(balances, series);
    }
}
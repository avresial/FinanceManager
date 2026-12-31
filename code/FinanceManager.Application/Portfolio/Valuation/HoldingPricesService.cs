using FinanceManager.Application.MoneyFlow;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Portfolio.Valuation;

public sealed class HoldingPricesService(IInvestmentTransactionRepository trades, IAssetListingRepository listings,
    IPriceQuoteRepository quotes, IBondTransactionReader bonds, BondDashboardContext context, MoneyFlowRateCache fx,
    ILogger<HoldingPricesService> logger)
{
    public const int MaxHoldings = 200;
    private const int _weeks = 53;

    public async Task<PortfolioPricesDto> GetAsync(int owner, Currency target, DateOnly date, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var cutoff = date < DateOnly.FromDateTime(now) ? date.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc) : now;
        var end = cutoff.Date;
        date = DateOnly.FromDateTime(end);
        var start = end.AddYears(-1).AddDays(1);
        var positions = await trades.GetHoldingsByUserAsOf(owner, date, ct);
        var bondPositions = (await bonds.GetPositions(owner, cutoff, ct)).Where(p => p.Value > 0).OrderBy(p => p.PartitionId).ToList();
        var held = positions.OrderBy(p => p.AssetListingId).Take(MaxHoldings).ToList();
        var selectedBonds = bondPositions.Take(MaxHoldings - held.Count).ToList();
        var ids = held.Select(h => h.AssetListingId).ToHashSet();
        var details = await context.LoadReferencedDetailsAsync(selectedBonds.Select(p => p.PartitionId), ct);
        var assets = (await listings.GetByIds(ids, ct)).ToDictionary(l => l.Id);
        var history = ids.Count == 0 ? [] : await quotes.GetRangeBestFirst(ids, start, cutoff, ct);
        var inputs = ids.Count == 0 ? [] : (await trades.GetCapitalFlowInputsByUser(owner, date, ct))
            .Where(t => ids.Contains(t.AssetListingId)).ToList();
        var flows = inputs.ToLookup(t => t.AssetListingId);
        var observations = history.ToLookup(q => q.AssetListingId);

        // One common interval per currency covers both the trade-date basis and the observed closes.
        var first = inputs.Select(t => t.TradeDate.ToDateTime(TimeOnly.MinValue)).Append(start).Min();
        var period = new RateCalculationPeriod(first, end);
        var currencies = inputs.Select(t => DefaultCurrency.MinorQuoteUnits.GetValueOrDefault(t.Currency.Trim()) ?? t.Currency.Trim())
            .Concat(history.Select(q => q.Currency))
            .Concat(details.Values.Select(d => d.Currency.ShortName));
        var rates = await LoadRatesAsync(currencies, target, period, ct);

        decimal? Rate(string code, DateTime day) => string.Equals(code, target.ShortName, StringComparison.OrdinalIgnoreCase)
            ? 1m : rates[code].TryGetValue(day, out var rate) ? rate : null;

        List<HoldingPricesDto> rows = [];
        var duplicateTickers = held.GroupBy(h => h.Ticker).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var holding in held)
        {
            ct.ThrowIfCancellationRequested();
            var id = holding.AssetListingId;
            var cost = InvestmentCapitalSeriesService.RemainingCost(flows[id], target, end, rates);
            var prices = new decimal?[_weeks];
            // The repository orders by newest day and then daily precedence. Never carry a close into another week.
            var closingQuote = false;
            foreach (var week in observations[id].GroupBy(q => (end - q.PriceTime.UtcDateTime.Date).Days / 7))
            {
                var quote = week.First();
                if (quote.Price <= 0m) continue;
                if (week.Key == 0) closingQuote = true;
                prices[_weeks - 1 - week.Key] = quote.Price * Rate(quote.Currency, quote.PriceTime.UtcDateTime.Date);
            }
            var value = prices[^1] * holding.Units;
            var reason = holding.Units < 0 ? "Oversold" : !closingQuote ? "No recent price" :
                value is null ? "No exchange rate" : cost is null ? "Cost or exchange rate unavailable" : null;
            var kind = holding.AssetType == AssetType.MutualFund ? "Mutual fund" : holding.AssetType.ToString();
            var name = assets.GetValueOrDefault(id)?.Asset.Name ?? holding.Ticker;
            if (duplicateTickers.Contains(holding.Ticker)) name += $" ({holding.ExchangeName})";
            rows.Add(new($"listing-{id}", name, kind, holding.Ticker, holding.Units, cost, value, prices, reason));
        }

        var valuation = new PooledBondValuation(context, date);
        foreach (var position in selectedBonds)
        {
            ct.ThrowIfCancellationRequested();
            var id = position.PartitionId;
            var prices = new decimal?[_weeks];
            var key = $"bond-{id}";
            if (!details.TryGetValue(id, out var bond))
            {
                rows.Add(new(key, $"Bond {id}", "Bond", null, position.Value, null, null, prices, "Missing bond details"));
                continue;
            }
            var code = bond.Currency.ShortName;
            var cost = bond.UnitValue > 0 ? position.Value * bond.UnitValue * Rate(code, end) : null;
            var lots = position.RemainingLots().ToList();
            for (var i = 0; i < _weeks; i++)
            {
                var day = date.AddDays(-7 * i);
                prices[_weeks - 1 - i] = UnitPrice(valuation, id, lots, day) * Rate(code, end.AddDays(-7 * i));
            }
            var value = prices[^1] * position.Value;
            rows.Add(new(key, bond.Name, "Bond", null, position.Value, cost, value, prices,
                bond.UnitValue <= 0 ? "No face value" : cost is null ? "No exchange rate" : value is null ? "No bond price" : null));
        }
        return new(target.ShortName, rows.OrderByDescending(r => r.Value).ToList(), positions.Count + bondPositions.Count - rows.Count);
    }

    private async Task<Dictionary<string, IReadOnlyDictionary<DateTime, decimal>>> LoadRatesAsync(
        IEnumerable<string> currencies, Currency target, RateCalculationPeriod period, CancellationToken ct)
    {
        Dictionary<string, IReadOnlyDictionary<DateTime, decimal>> rates = new(StringComparer.OrdinalIgnoreCase);
        foreach (var code in currencies.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(code, target.ShortName, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                rates[code] = await fx.GetAsync(new Currency(0, code, code), target, period.FxStart, period.End, ct, fillBeforeFirstRate: false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Holding rates unavailable for {Currency} to {Target}", code, target.ShortName);
                rates[code] = new Dictionary<DateTime, decimal>();
            }
        }
        return rates;
    }

    // Only the remaining lots already accruing on that day contribute to the unit price.
    private static decimal? UnitPrice(PooledBondValuation valuation, int id, List<(DateOnly Date, decimal Units)> lots, DateOnly day)
    {
        decimal total = 0, units = 0;
        foreach (var lot in lots)
        {
            if (day < lot.Date) continue;
            var position = new OwnerLedgerPosition(id, lot.Units, lot.Date.ToDateTime(TimeOnly.MinValue), null);
            if (!valuation.TryValueOn(position, day, out var price) || price <= 0) return null;
            total += price;
            units += lot.Units;
        }
        return units > 0 ? total / units : null;
    }
}
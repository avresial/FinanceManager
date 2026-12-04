using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.Transactions.Investments;

/// <summary>Values each open position in its last trade currency for the owner's holdings list.</summary>
public sealed class OwnerInvestmentHoldingsService(
    IInvestmentTransactionRepository transactionRepository,
    InvestmentTransactionPriceRecoveryService priceRecoveryService,
    IInvestmentValuationService valuationService)
{
    public async Task<IReadOnlyList<InvestmentHoldingDto>> GetHoldingsAsync(int ownerId, DateOnly date, CancellationToken cancellationToken)
    {
        var holdings = await transactionRepository.GetHoldingsByUserAsOf(ownerId, date, cancellationToken);
        if (holdings.Count == 0) return [];

        var prices = (await transactionRepository.GetLatestPricesByUserAsOf(ownerId, date,
            holdings.Select(h => h.AssetListingId).ToList(), cancellationToken)).ToDictionary(p => p.AssetListingId);
        var missing = prices.Values.Where(p => p.UnitPrice <= 0).Select(p => p.AssetListingId).ToList();
        if (missing.Count > 0)
        {
            var trades = await transactionRepository.GetLatestUnpricedTradesByUserAsOf(ownerId, date, missing, cancellationToken);
            await priceRecoveryService.RecoverMissingPricesAsync(trades, ownerId, cancellationToken);
            foreach (var trade in trades)
                prices[trade.AssetListingId] = new(trade.AssetListingId, trade.Currency, trade.UnitPrice);
        }

        var values = new Dictionary<long, InvestmentHoldingDto>();
        foreach (var group in holdings.Where(h => prices.ContainsKey(h.AssetListingId)).GroupBy(h => prices[h.AssetListingId].Currency))
        {
            var minor = DefaultCurrency.MinorQuoteUnits.TryGetValue(group.Key, out var major);
            var code = major ?? group.Key;
            var currency = new Currency(0, code, code);
            var valued = await valuationService.GetHoldingValuesInTargetCurrencyAsync(ownerId, group.ToList(), currency,
                date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), cancellationToken);
            foreach (var row in valued)
            {
                var id = row.Holding.AssetListingId;
                var lastTradePrice = prices[id].UnitPrice;
                var value = row.HasValue ? row.Value * (minor ? 100m : 1m) : row.Holding.Units * lastTradePrice;
                var basis = !row.HasValue ? InvestmentHoldingValueBasis.LastTradePrice
                    : row.IsPriced ? InvestmentHoldingValueBasis.Market : InvestmentHoldingValueBasis.PurchaseCost;
                values[id] = row.Holding.ToDto(group.Key, lastTradePrice, value, basis);
            }
        }
        return holdings.Where(h => values.ContainsKey(h.AssetListingId)).Select(h => values[h.AssetListingId]).ToList();
    }
}
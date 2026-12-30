using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Transactions.Investments;

/// <summary>
/// Recovers and saves missing unit prices before the caller returns the transactions.
/// </summary>
public sealed class InvestmentTransactionPriceRecoveryService(
    IInvestmentTransactionRepository transactionRepository,
    IInvestmentPriceProvider priceProvider,
    ICacheInvalidator dashboardCacheInvalidator,
    ILogger<InvestmentTransactionPriceRecoveryService> logger)
{
    /// <summary>
    /// Recovers missing prices on <paramref name="transactions"/> in place. A trade keeps its previous
    /// price when the repository reports that the price was not saved.
    /// </summary>
    public async Task RecoverMissingPricesAsync(
        IReadOnlyList<InvestmentTransaction> transactions,
        int userId,
        CancellationToken cancellationToken)
    {
        var recoveredAny = false;
        var groups = transactions
            .Where(x => x.UnitPrice <= 0m && !string.IsNullOrWhiteSpace(x.Currency))
            .GroupBy(x => (x.AssetListingId, x.Currency, x.PostingDate))
            .ToList();

        async Task SaveAsync(List<(InvestmentTransaction Trade, decimal Price)> updates)
        {
            if (updates.Count == 0) return;
            var byId = updates.ToDictionary(x => x.Trade.EntryId);
            await foreach (var id in transactionRepository.SetMissingUnitPrices(userId, updates, cancellationToken))
            {
                var (trade, price) = byId[id];
                trade.UnitPrice = price;
                recoveredAny = true;
            }
        }

        try
        {
            Dictionary<(long AssetListingId, string Currency, DateTime PostingDate), decimal> stored = [];
            foreach (var currency in groups.GroupBy(group => group.Key.Currency))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var prices = await priceProvider.GetStoredPricesInTargetCurrencyAsync(
                        [.. currency.Select(g => (g.Key.AssetListingId, g.Key.PostingDate))],
                        new Currency(0, currency.Key, currency.Key), cancellationToken);
                    foreach (var group in currency)
                    {
                        if (prices.TryGetValue((group.Key.AssetListingId, group.Key.PostingDate), out var price) && price > 0m)
                            stored[group.Key] = price;
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Failed to read stored prices in {Currency}. Retrying individually.", currency.Key);
                }
            }

            await SaveAsync([.. groups.Where(g => stored.ContainsKey(g.Key))
                .SelectMany(g => g.Select(trade => (trade, stored[g.Key])))]);
            // A rejected update means the trade changed. Never retry it with a provider price.
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stored.ContainsKey(group.Key)) continue;
                decimal price;
                try
                {
                    var currency = new Currency(0, group.Key.Currency, group.Key.Currency);
                    price = await priceProvider.GetPriceInTargetCurrencyAsync(
                        group.Key.AssetListingId,
                        currency,
                        group.Key.PostingDate,
                        cancellationToken);
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Price recovery cancelled for listing {ListingId} on {TradeDate}.", group.Key.AssetListingId, group.Key.PostingDate);
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    logger.LogDebug(ex, "Price recovery cancelled or timed out for listing {ListingId} on {TradeDate}; continuing.", group.Key.AssetListingId, group.Key.PostingDate);
                    continue;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Failed to recover price for listing {ListingId} on {TradeDate}", group.Key.AssetListingId, group.Key.PostingDate);
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (price <= 0m) continue;

                await SaveAsync([.. group.Select(trade => (trade, price))]);
            }
        }
        catch when (recoveredAny)
        {
            // Saved updates persist even when recovery stops early, so the dashboard must not keep stale values.
            await InvalidateAfterInterruptedRecoveryAsync(userId);
            throw;
        }

        if (recoveredAny)
            await dashboardCacheInvalidator.InvalidateUser(userId);
    }

    // An invalidation failure must not replace the cancellation or repository exception that stopped recovery.
    private async Task InvalidateAfterInterruptedRecoveryAsync(int userId)
    {
        try
        {
            await dashboardCacheInvalidator.InvalidateUser(userId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to invalidate the dashboard cache for user {UserId} after interrupted price recovery.", userId);
        }
    }
}
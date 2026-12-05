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
        var missingPrices = transactions
            .Where(x => x.UnitPrice <= 0m && !string.IsNullOrWhiteSpace(x.Currency))
            .GroupBy(x => new
            {
                x.AssetListingId,
                x.Currency,
                x.TradeDate
            });

        try
        {
            foreach (var group in missingPrices)
            {
                decimal price;
                try
                {
                    var currency = new Currency(0, group.Key.Currency, group.Key.Currency);
                    price = await priceProvider.GetPriceInTargetCurrencyAsync(
                        group.Key.AssetListingId,
                        currency,
                        group.Key.TradeDate.ToDateTime(TimeOnly.MinValue),
                        cancellationToken);
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Price recovery cancelled for listing {ListingId} on {TradeDate}.", group.Key.AssetListingId, group.Key.TradeDate);
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    logger.LogDebug(ex, "Price recovery cancelled or timed out for listing {ListingId} on {TradeDate}; continuing.", group.Key.AssetListingId, group.Key.TradeDate);
                    continue;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Failed to recover price for listing {ListingId} on {TradeDate}", group.Key.AssetListingId, group.Key.TradeDate);
                    continue;
                }

                if (price <= 0m) continue;

                // ponytail: one save per recovered trade; batch updates only if accounts accumulate a large backlog.
                // The save writes only the price, and only while the stored trade is still unpriced and unchanged,
                // so an edit or price saved while the provider call ran is never overwritten.
                foreach (var transaction in group)
                {
                    if (!await transactionRepository.SetMissingUnitPrice(transaction, price, cancellationToken)) continue;
                    transaction.UnitPrice = price;
                    recoveredAny = true;
                }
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
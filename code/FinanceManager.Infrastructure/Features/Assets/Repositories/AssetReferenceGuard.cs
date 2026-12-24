using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FinanceManager.Infrastructure.Features.Assets.Repositories;

/// <summary>
/// Protects asset, listing and price-source deletes. Trades and dividends block a listing. Quotes on a listing
/// outside the removed set block a source; a removed listing's own quotes on its own sources go with it.
/// Database foreign keys are the last line of defence and map only the three known constraints to a conflict.
/// </summary>
internal static class AssetReferenceGuard
{
    private const string _transactionsConstraint = "FK_InvestmentTransactions_AssetListings_AssetListingId";
    private const string _dividendsConstraint = "FK_DividendPayments_AssetListings_AssetListingId";
    private const string _savedPricesConstraint = "FK_PriceQuotes_MarketDataSymbols_MarketDataSymbolId";

    public static async Task EnsureNoTradeOrDividendHistory(AppDbContext context, IReadOnlyList<long> listingIds, CancellationToken cancellationToken)
    {
        if (listingIds.Count == 0) return;
        if (await context.InvestmentTransactions.AnyAsync(x => listingIds.Contains(x.AssetListingId), cancellationToken))
            throw new AssetReferenceConflictException(AssetReferenceConflictReason.Transactions);
        if (await context.DividendPayments.AnyAsync(x => listingIds.Contains(x.AssetListingId), cancellationToken))
            throw new AssetReferenceConflictException(AssetReferenceConflictReason.Dividends);
    }

    /// <summary>Quotes that reference one of the symbols but belong to a listing outside the removed set block the delete.
    /// An empty <paramref name="removedListingIds"/> means every referencing quote blocks it.</summary>
    public static async Task EnsureNoQuotesOutside(AppDbContext context, IReadOnlyList<long> symbolIds, IReadOnlyList<long> removedListingIds, CancellationToken cancellationToken)
    {
        if (symbolIds.Count == 0) return;
        if (await context.PriceQuotes.AnyAsync(
                x => x.MarketDataSymbolId != null
                    && symbolIds.Contains(x.MarketDataSymbolId.Value)
                    && !removedListingIds.Contains(x.AssetListingId),
                cancellationToken))
            throw new AssetReferenceConflictException(AssetReferenceConflictReason.SavedPrices);
    }

    /// <summary>
    /// Removes quotes of the removed listings that point at their own sources. Done explicitly because the database
    /// restricts deleting a source that a quote still references, and the cascade order from the listing is not guaranteed.
    /// </summary>
    public static async Task RemoveOwnQuotesReferencing(AppDbContext context, IReadOnlyList<long> symbolIds, IReadOnlyList<long> removedListingIds, CancellationToken cancellationToken)
    {
        if (symbolIds.Count == 0) return;
        var quotes = await context.PriceQuotes
            .Where(x => x.MarketDataSymbolId != null && symbolIds.Contains(x.MarketDataSymbolId.Value)
                && removedListingIds.Contains(x.AssetListingId))
            .ToListAsync(cancellationToken);
        context.PriceQuotes.RemoveRange(quotes);
    }

    public static async Task SaveRemovalAsync(AppDbContext context, CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (MapConstraint(exception) is not null)
        {
            throw new AssetReferenceConflictException(MapConstraint(exception)!.Value);
        }
        catch (Exception exception) when (exception.IsWriteConflict())
        {
            throw new AssetChangeRefusedException(exception);
        }
    }

    // Only the three known foreign keys become conflicts. Any other database failure is rethrown unchanged.
    private static AssetReferenceConflictReason? MapConstraint(DbUpdateException exception) => exception.InnerException switch
    {
        PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } postgres => FromConstraintName(postgres.ConstraintName),
        // SQL Server error 547 names the violated constraint in its message.
        SqlException { Number: 547 } sqlServer => FromMessage(sqlServer.Message),
        _ => null,
    };

    private static AssetReferenceConflictReason? FromConstraintName(string? name) => name switch
    {
        _transactionsConstraint => AssetReferenceConflictReason.Transactions,
        _dividendsConstraint => AssetReferenceConflictReason.Dividends,
        _savedPricesConstraint => AssetReferenceConflictReason.SavedPrices,
        _ => null,
    };

    private static AssetReferenceConflictReason? FromMessage(string message) =>
        message.Contains(_transactionsConstraint, StringComparison.Ordinal) ? AssetReferenceConflictReason.Transactions
        : message.Contains(_dividendsConstraint, StringComparison.Ordinal) ? AssetReferenceConflictReason.Dividends
        : message.Contains(_savedPricesConstraint, StringComparison.Ordinal) ? AssetReferenceConflictReason.SavedPrices
        : null;
}
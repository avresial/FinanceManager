using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Assets.Pricing;

public class InvestmentPriceBackfillService(
    IInvestmentTransactionRepository transactionRepository,
    IInvestmentPriceProvider priceProvider,
    IPriceQuoteRepository quoteRepository,
    PriceUpdateTurn turn,
    ILogger<InvestmentPriceBackfillService> logger) : IInvestmentPriceBackfillService
{
    private const int _maxListingsPerRead = 300;
    private const int _maxListingDaysPerRead = 16_000;

    public async Task<InvestmentPriceBackfillResult> BackfillAsync(DateTime start, DateTime end, CancellationToken ct = default)
    {
        var listingIds = await transactionRepository.GetDistinctAssetListingIds(ct);

        var covered = 0;
        await turn.RunAsync(async () =>
        {
            var useBatch = start != default && end != default && end >= start && MarketCalendar.HasMarketDay(start.Date, end.Date);
            if (!useBatch)
            {
                foreach (var listingId in listingIds)
                {
                    ct.ThrowIfCancellationRequested();
                    if (await priceProvider.EnsureQuotesAsync(listingId, start, end, ct)) covered++;
                }

                return;
            }

            var days = (end.Date - start.Date).Days + 1;
            var batchSize = Math.Clamp(_maxListingDaysPerRead / days, 1, _maxListingsPerRead);
            foreach (var ids in listingIds.Chunk(batchSize))
                covered += await EnsureBatchAsync(ids, start, end, ct);
        }, ct);

        var result = new InvestmentPriceBackfillResult(listingIds.Count, covered, listingIds.Count - covered);
        logger.LogInformation(
            "Price backfill for {Start:yyyy-MM-dd}..{End:yyyy-MM-dd} finished: {Listings} listings, {Covered} covered, {Uncovered} without quotes.",
            start, end, result.Listings, result.Covered, result.Uncovered);
        return result;
    }

    private async Task<int> EnsureBatchAsync(long[] ids, DateTime start, DateTime end, CancellationToken ct)
    {
        var covered = await ReadCoveredAsync(ids, start.Date, end.Date, ct);
        var count = 0;
        var refresh = false;
        for (var index = 0; index < ids.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var id = ids[index];
            if (refresh && covered.Contains(id))
            {
                // A provider call can take seconds. Read the next run of covered listings again
                // so quote deletions and source changes during the wait can trigger a fetch.
                var next = index + 1;
                while (next < ids.Length && covered.Contains(ids[next])) next++;
                var remaining = ids[index..next];
                var current = await ReadCoveredAsync(remaining, start.Date, end.Date, ct);
                covered.ExceptWith(remaining);
                covered.UnionWith(current);
                refresh = false;
            }

            if (covered.Contains(id))
            {
                count++;
                continue;
            }

            // Keep the original ordered, rate-limited fetch path and its per-listing rechecks.
            if (await priceProvider.EnsureQuotesAsync(id, start, end, ct)) count++;
            refresh = true;
        }

        return count;
    }

    private async Task<HashSet<long>> ReadCoveredAsync(long[] ids, DateTime start, DateTime end, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var quotes = await quoteRepository.GetRangeBestFirstWithSources(ids, PriceQuoteCoverage.DayStart(start), PriceQuoteCoverage.DayEnd(end), ct);
        HashSet<long> covered = [];
        foreach (var listingQuotes in quotes.ToLookup(quote => quote.AssetListingId))
        {
            ct.ThrowIfCancellationRequested();
            var listingId = listingQuotes.Key;
            if (listingId <= 0) continue;

            // Only sources linked to neighbouring quotes can fill an internal gap. Reading
            // them with the quotes keeps the check independent of a separate catalog snapshot.
            var linkedSources = listingQuotes.Select(quote => quote.MarketDataSymbol)
                .OfType<MarketDataSymbol>()
                .Where(source => source.AssetListingId == listingId)
                .DistinctBy(source => source.Id);
            if (!PriceQuoteCoverage.IsPriceMissing(listingQuotes.ToArray(), linkedSources, start, end))
                covered.Add(listingId);
        }

        return covered;
    }
}
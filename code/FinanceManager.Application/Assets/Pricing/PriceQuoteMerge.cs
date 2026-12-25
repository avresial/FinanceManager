using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>Decides which prices of a source's answer may be stored next to the prices that are already there.</summary>
internal static class PriceQuoteMerge
{
    /// <summary>
    /// How far two sources may differ on a shared day. Their closes for one listing normally differ by well under 1%;
    /// a split or a year of dividends that only one of them adjusts for makes more than 2%.
    /// </summary>
    private const decimal _tolerance = 0.02m;

    /// <summary>
    /// A source always replaces its own prices, so a corrected symbol or a split leaves no mix. It never replaces a
    /// manual price or another source's price. Days without a price are filled only if they fit the other sources'
    /// prices around them, because one source can report adjusted and another unadjusted closes.
    /// </summary>
    public static List<PriceQuote> SelectStorable(
        IReadOnlyList<PriceQuote> stored, IReadOnlyList<PriceQuote> fetched, MarketDataProvider provider)
    {
        var pricedDays = stored.Select(q => q.PriceTime.Date).ToHashSet();
        // A manual price is a person's own estimate and says nothing about the scale of a source.
        var automatic = stored.Where(q => q.QuoteType != PriceQuoteType.Manual).ToLookup(q => q.PriceTime.Date);
        var hasOtherSource = automatic.Any(day => day.Any(q => !IsOwn(q)));

        List<PriceQuote> storable = [];
        List<PriceQuote> gap = [];
        PriceQuote? before = null;
        foreach (var quote in fetched.OrderBy(q => q.PriceTime))
        {
            var day = quote.PriceTime.Date;
            if (!pricedDays.Contains(day)) gap.Add(quote);
            if (!automatic.Contains(day)) continue;

            CloseGap(after: quote);
            before = quote;
            if (automatic[day].Any(IsOwn)) storable.Add(quote);
        }

        CloseGap(after: null);
        return storable;

        bool IsOwn(PriceQuote quote) => quote.Provider == provider && quote.QuoteType == PriceQuoteType.EndOfDay;

        void CloseGap(PriceQuote? after)
        {
            if (gap.Count > 0)
            {
                List<PriceQuote> neighbours = [];
                if (before is not null && IsClose(before, gap[0])) neighbours.Add(before);
                if (after is not null && IsClose(gap[^1], after)) neighbours.Add(after);
                if (!hasOtherSource || (neighbours.Count > 0 && neighbours.All(FitsStoredPrice))) storable.AddRange(gap);
            }

            gap.Clear();
        }

        bool FitsStoredPrice(PriceQuote shared) => automatic[shared.PriceTime.Date].Any(q => IsOwn(q)
            || (string.Equals(q.Currency, shared.Currency, StringComparison.OrdinalIgnoreCase)
                && Math.Abs(q.Price - shared.Price) <= _tolerance * q.Price));
    }

    private static bool IsClose(PriceQuote earlier, PriceQuote later) =>
        (later.PriceTime.Date - earlier.PriceTime.Date).Days <= PriceQuoteCoverage.FetchLookbackDays;
}

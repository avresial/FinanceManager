using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Decides how much history each series is judged on. That is 25 months, which hold two yearly charges but not the third one that
/// ties a new yearly price to its old one. Only for such a price change are the charges from before the 25 months read too.
/// Pure: no I/O.
/// </summary>
internal static class RecurringYearlyHistory
{
    private const int _analysedMonths = 25;

    /// <summary>
    /// The first day to load. A yearly series needs its last two charges in the 25 months, so the one before them is at most a
    /// year and the schedule tolerance older.
    /// </summary>
    public static DateTime LoadFrom(DateTime asOf) =>
        AnalysedFrom(asOf).Date.AddDays(-RecurringCadenceRules.MonthBasedToleranceDays).AddYears(-1);

    /// <summary>
    /// What <see cref="RecurringPatternDetector.DetectCandidates"/> finds in the last 25 months, and yearly expense series that
    /// changed their price and need an older charge to show it.
    /// </summary>
    public static List<RecurringPattern> DetectCandidates(IReadOnlyList<RecurringEntry> entries, DateTime asOf, bool isIncome, string currency,
        CancellationToken cancellationToken = default)
    {
        var analysedFrom = AnalysedFrom(asOf);
        var analysed = entries.Where(x => x.Date >= analysedFrom).ToList();
        var merchants = new SimilarMerchants((isIncome ? analysed : entries).Select(x => x.Merchant), cancellationToken);
        var results = RecurringPatternDetector.DetectCandidates(analysed, merchants, asOf, isIncome, currency, cancellationToken);
        if (isIncome) return results;

        var older = entries.Where(x => x.Date < analysedFrom).ToList();
        foreach (var merchant in MerchantsWithYearlyCharges(older, analysed, merchants))
        {
            var ofMerchant = entries.Where(x => merchants.AreSame(merchant, x.Merchant)).ToList();
            foreach (var series in RecurringPatternDetector.DetectCandidates(ofMerchant, merchants, asOf, isIncome, currency, cancellationToken))
                if (NeedsOlderHistory(series, analysedFrom) && WasFoundAtItsNewPrice(series, ofMerchant, merchants, cancellationToken)) Add(results, series);
        }

        return results;
    }

    private static DateTime AnalysedFrom(DateTime asOf) => asOf.AddMonths(-_analysedMonths);

    // Only those merchants are analysed again that charged a similar amount a year after an older charge, and anything a year after
    // that.
    private static List<string> MerchantsWithYearlyCharges(
        List<RecurringEntry> older,
        List<RecurringEntry> analysed,
        SimilarMerchants merchants)
    {
        var byDate = analysed.ToLookup(x => x.Date.Date);
        IEnumerable<RecurringEntry> ChargesAYearAfter(RecurringEntry entry) =>
            RecurringCadenceRules.NextChargeDates(entry.Date, RecurringCadence.Annual).SelectMany(date => byDate[date]);

        return older
            .Where(first => ChargesAYearAfter(first).Any(second =>
                RecurringAmounts.AreSimilar(first.Amount, second.Amount)
                && merchants.AreSame(first.Merchant, second.Merchant)
                && ChargesAYearAfter(second).Any(third => merchants.AreSame(first.Merchant, third.Merchant))))
            .Select(x => x.Merchant)
            .DistinctBy(merchants.KeyOf)
            .ToList();
    }

    // The older charges only show that the price changed: the last two charges must be in the 25 months, so an overdue series ends
    // when one without a price change does. With two charges at the old price in the 25 months, those alone decide.
    private static bool NeedsOlderHistory(RecurringPattern series, DateTime analysedFrom)
    {
        var charges = series.Result.Charges;
        var olderCharges = charges.Count(x => x.Date < analysedFrom.Date);
        return series.Result.Cadence is RecurringCadence.Annual
            && series.PreviousReferenceAmounts.Count > 0
            && olderCharges > 0
            && charges[^2].Date >= analysedFrom.Date
            && charges.Count - series.CurrentPriceCharges - olderCharges < 2;
    }

    // Older purchases can make a merchant look more regular than it did, so the 25 months before the first charge at the new price
    // must have shown the change too. Older history keeps such a series and never finds one of its own.
    private static bool WasFoundAtItsNewPrice(
        RecurringPattern series,
        List<RecurringEntry> ofMerchant,
        SimilarMerchants merchants,
        CancellationToken cancellationToken)
    {
        var changedOn = series.Result.Charges[^series.CurrentPriceCharges].Date;
        var known = ofMerchant.Where(x => x.Date >= AnalysedFrom(changedOn) && x.Date.Date <= changedOn).ToList();
        return RecurringPatternDetector.DetectCandidates(known, merchants, changedOn, isIncome: false, cancellationToken: cancellationToken).Any(x =>
            x.PreviousReferenceAmounts.Count > 0
            && x.Result.LastChargeDate == changedOn
            && EntryIds(x).All(EntryIds(series).Contains));
    }

    // It replaces the part of itself that the 25 months show as a yearly series at the new price. A charge that belongs to any
    // other series stays there.
    private static void Add(List<RecurringPattern> results, RecurringPattern series)
    {
        var entries = EntryIds(series).ToHashSet();
        var overlapping = results.Where(x => EntryIds(x).Any(entries.Contains)).ToList();
        if (overlapping.Any(x => x.Result.Cadence is not RecurringCadence.Annual || !EntryIds(x).All(entries.Contains))) return;

        results.RemoveAll(overlapping.Contains);
        results.Add(series with { UsesOlderHistory = true });
    }

    private static IEnumerable<long> EntryIds(RecurringPattern series) => series.Result.Entries.Select(x => x.EntryId);
}
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Groups transactions into merchant/amount clusters and keeps the clusters that repeat on a
/// still-active cadence, have enough evidence of being recurring and a meaningful monthly amount.
/// Pure: no I/O.
/// </summary>
internal static class RecurringPatternDetector
{
    private const decimal _minimumMonthlyAverage = 5m;

    /// <summary>The series with enough evidence to be reported as recurring.</summary>
    public static List<RecurringPattern> Detect(IEnumerable<RecurringEntry> entries, DateTime asOf, bool isIncome, string currency = "") =>
        DetectCandidates(entries, asOf, isIncome, currency).Where(x => x.HasEnoughEvidence).ToList();

    /// <summary>Every active series that repeats on a cadence, including those too weak to be reported.</summary>
    /// <param name="currency">Code of the currency all <paramref name="entries"/> are in; written on the results, never used to group.</param>
    public static List<RecurringPattern> DetectCandidates(IEnumerable<RecurringEntry> entries, DateTime asOf, bool isIncome, string currency = "")
    {
        var allEntries = entries.ToList();
        return DetectCandidates(allEntries, new SimilarMerchants(allEntries.Select(x => x.Merchant)), asOf, isIncome, currency);
    }

    /// <inheritdoc cref="DetectCandidates(IEnumerable{RecurringEntry}, DateTime, bool, string)"/>
    /// <param name="merchants">Covers at least the merchants of <paramref name="allEntries"/>.</param>
    public static List<RecurringPattern> DetectCandidates(
        List<RecurringEntry> allEntries,
        SimilarMerchants merchants,
        DateTime asOf,
        bool isIncome,
        string currency = "",
        CancellationToken cancellationToken = default)
    {
        var clusters = Cluster(allEntries, merchants, cancellationToken)
            .Select(cluster => new RecurringCluster(cluster))
            .ToList();
        var groups = clusters.Select(x => x.Group).OfType<RecurringGroup>().ToList();
        var reportedByGroup = new Dictionary<RecurringGroup, bool>(ReferenceEqualityComparer.Instance);
        // Build the purchase index only if a group needs merchant-wide evidence.
        var purchasesByMerchant = new Lazy<SimilarMerchantLookup<RecurringEntry>>(() =>
        {
            var lookup = new SimilarMerchantLookup<RecurringEntry>(merchants);
            foreach (var entry in allEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lookup.AddByExactKey(entry.Merchant, entry);
            }

            return lookup;
        });
        var scheduledEntries = isIncome ? null : groups
            .Where(group => group.IsOnSchedule)
            .SelectMany(group => group.Entries)
            .ToHashSet<RecurringEntry>(ReferenceEqualityComparer.Instance);
        var ownEntries = new HashSet<RecurringEntry>(ReferenceEqualityComparer.Instance);
        // Judged against the groups as they are before any join, so a price change never alters another series.
        bool IsReported(RecurringGroup group)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isIncome) return true;
            if (reportedByGroup.TryGetValue(group, out var reported)) return reported;

            reported = HasEnoughEvidence(group, groups, purchasesByMerchant, scheduledEntries!, ownEntries);
            reportedByGroup.Add(group, reported);
            return reported;
        }

        // Income has no price: a changed salary is not a changed subscription.
        var results = isIncome ? groups : RecurringPriceChanges.Join(clusters, merchants, IsReported, cancellationToken);

        return results
            .Where(group => asOf.Date - group.Occurrences[^1].Date <= RecurringCadenceRules.MaximumAge(group.Cadence))
            .Select(group => BuildPattern(group, asOf, isIncome, IsReported(group), currency))
            .Where(x => x.Result.MonthlyCost >= _minimumMonthlyAverage)
            .ToList();
    }

    // Entries join the first cluster with a similar merchant whose amounts all stay within tolerance
    // of the cluster's median once the entry is added.
    private static List<List<RecurringEntry>> Cluster(
        IEnumerable<RecurringEntry> entries,
        SimilarMerchants merchants,
        CancellationToken cancellationToken)
    {
        var result = new List<List<RecurringEntry>>();
        // By the merchant that started the cluster: a later one can be similar to it and still differ from the others.
        var byMerchant = new SimilarMerchantLookup<(List<RecurringEntry> Entries, RecurringClusterAmounts Amounts)>(merchants);

        foreach (var entry in entries.OrderBy(x => x.Date))
        {
            cancellationToken.ThrowIfCancellationRequested();
            (List<RecurringEntry> Entries, RecurringClusterAmounts Amounts)? found = null;
            foreach (var candidate in byMerchant.Find(entry.Merchant))
            {
                if (!candidate.Amounts.Fits(entry.Amount)) continue;
                found = candidate;
                break;
            }

            var cluster = found ?? ([], new());
            if (found is null)
            {
                result.Add(cluster.Entries);
                byMerchant.Add(entry.Merchant, cluster);
            }

            cluster.Entries.Add(entry);
            cluster.Amounts.Add(entry.Amount);
        }

        return result;
    }

    // A steady amount on schedule is enough on its own. Every other group must make up for what it
    // lacks: it is trusted only when the merchant has few irregular purchases, or, for varying
    // amounts that keep the schedule, when it has repeated twice as often as usually required.
    // Asked of expenses only: income has no irregular shopping to filter out, and paydays can move by
    // more than a week around holidays.
    private static bool HasEnoughEvidence(
        RecurringGroup group,
        List<RecurringGroup> groups,
        Lazy<SimilarMerchantLookup<RecurringEntry>> purchasesByMerchant,
        HashSet<RecurringEntry> scheduledEntries,
        HashSet<RecurringEntry> ownEntries)
    {
        if (!group.IsOnSchedule)
            return group.HasSteadyAmount && IsMostlyRegularMerchant(group, groups, purchasesByMerchant, scheduledEntries, ownEntries);

        return group.HasSteadyAmount
            || group.Occurrences.Count >= RecurringCadenceRules.MinimumOccurrences(group.Cadence) * 2
            || IsMostlyRegularMerchant(group, groups, purchasesByMerchant, scheduledEntries, ownEntries);
    }

    // At least 75% of the merchant's purchases belong to this group or to another scheduled group,
    // or all of them together keep the group's schedule (a monthly bill whose amount changes widely).
    private static bool IsMostlyRegularMerchant(
        RecurringGroup group,
        List<RecurringGroup> groups,
        Lazy<SimilarMerchantLookup<RecurringEntry>> purchasesByMerchant,
        HashSet<RecurringEntry> scheduledEntries,
        HashSet<RecurringEntry> ownEntries)
    {
        var merchant = group.Entries[0].Merchant;
        var purchaseBuckets = purchasesByMerchant.Value.FindSimilarBuckets(merchant);
        // A joined group was absent from the original evidence. Its entries count only if
        // they already belonged to a scheduled group before the join.
        ownEntries.Clear();
        if (!group.IsOnSchedule && groups.Contains(group))
            ownEntries.UnionWith(group.Entries);

        var purchaseCount = 0;
        var regularCount = 0;
        foreach (var bucket in purchaseBuckets)
        {
            purchaseCount += bucket.Count;
            foreach (var purchase in bucket)
            {
                if (scheduledEntries.Contains(purchase) || ownEntries.Contains(purchase))
                    regularCount++;
            }
        }

        if (regularCount * 4 >= purchaseCount * 3) return true;

        var dates = purchaseBuckets
            .SelectMany(bucket => bucket).Select(x => x.Date.Date).Distinct().Order().ToList();
        return RecurringCadenceRules.DetectFromDates(dates) == group.Cadence
            && RecurringCadenceRules.IsOnSchedule(dates, group.Cadence, hasSteadyAmount: false);
    }

    private static RecurringPattern BuildPattern(RecurringGroup group, DateTime asOf, bool isIncome, bool hasEnoughEvidence, string currency)
    {
        var name = group.Entries[0].Merchant;
        var occurrences = group.Occurrences;
        var cadence = group.Cadence;
        var referenceAmount = RecurringAmounts.Median(group.CurrentPriceEntries.Select(x => x.Amount));
        var last = occurrences[^1];
        // From the first charge at a new price on, only that price is a cost.
        var currentPriceSince = group.CurrentPriceEntries[0].Date.Date;
        var atCurrentPrice = occurrences.Where(x => x.Date >= currentPriceSince).ToList();
        var monthlyCost = RecurringCadenceRules.ToMonthly(atCurrentPrice.Average(x => x.Amount), cadence);
        var previous = occurrences[^2];
        var nextCharge = cadence.Advance(last.Date);
        while (nextCharge <= asOf.Date)
            nextCharge = cadence.Advance(nextCharge);

        return new(
            MerchantSimilarity.Normalize(name),
            referenceAmount,
            new RecurringTransactionResult
            {
                Name = name,
                Value = monthlyCost,
                Currency = currency,
                Cadence = cadence,
                LastChargeDate = last.Date,
                NextExpectedChargeDate = nextCharge,
                LastAmount = Math.Round(last.Amount, 2),
                PreviousAmount = Math.Round(previous.Amount, 2),
                CurrentPriceSince = group.PreviousReferenceAmounts.Count > 0 ? currentPriceSince : null,
                MonthlyCost = monthlyCost,
                AnnualCost = monthlyCost * 12m,
                IsIncome = isIncome,
                Entries = occurrences.SelectMany(x => x.Entries).Select(x => new RecurringTransactionEntryReference(x.EntryId)).ToList(),
                Charges = occurrences.Select(x => new RecurringCharge(x.Date, Math.Round(x.Amount, 2), currency)).ToList()
            },
            hasEnoughEvidence)
        {
            PreviousReferenceAmounts = group.PreviousReferenceAmounts,
            CurrentPriceCharges = atCurrentPrice.Count
        };
    }
}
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

    public static List<RecurringPattern> Detect(IEnumerable<RecurringEntry> entries, DateTime asOf, bool isIncome)
    {
        var allEntries = entries.ToList();
        var groups = Cluster(allEntries)
            .Select(CreateGroup)
            .OfType<RecurringGroup>()
            .ToList();

        return groups
            .Where(group => asOf.Date - group.Occurrences[^1].Date <= RecurringCadenceRules.MaximumAge(group.Cadence))
            .Where(group => HasEnoughEvidence(group, groups, allEntries))
            .Select(group => BuildPattern(group, asOf, isIncome))
            .Where(x => x.Result.MonthlyCost >= _minimumMonthlyAverage)
            .ToList();
    }

    // Entries join the first cluster with a similar merchant whose amounts all stay within tolerance
    // of the cluster's median once the entry is added.
    private static List<List<RecurringEntry>> Cluster(IEnumerable<RecurringEntry> entries)
    {
        var result = new List<List<RecurringEntry>>();

        foreach (var entry in entries.OrderBy(x => x.Date))
        {
            var cluster = result.FirstOrDefault(candidate =>
            {
                if (!MerchantSimilarity.IsSameMerchant(candidate[0].Merchant, entry.Merchant))
                    return false;

                List<RecurringEntry> prospective = [.. candidate, entry];
                var referenceAmount = RecurringAmounts.Median(prospective.Select(x => x.Amount));
                return prospective.All(item => RecurringAmounts.AreSimilar(referenceAmount, item.Amount));
            });

            if (cluster is null)
            {
                result.Add([entry]);
                continue;
            }

            cluster.Add(entry);
        }

        return result;
    }

    private static RecurringGroup? CreateGroup(List<RecurringEntry> entries)
    {
        var occurrences = entries
            .GroupBy(x => x.Date.Date)
            .Select(group => new Occurrence(
                group.Key,
                group.Sum(x => x.Amount),
                group.Select(x => new RecurringTransactionEntryReference(x.EntryId)).ToList()))
            .OrderBy(x => x.Date)
            .ToList();
        var dates = occurrences.Select(x => x.Date).ToList();
        if (RecurringCadenceRules.DetectFromDates(dates) is not RecurringCadence cadence) return null;

        var hasSteadyAmount = RecurringAmounts.AreSteady(entries.Select(x => x.Amount).ToList());
        var minimum = hasSteadyAmount
            ? RecurringCadenceRules.MinimumOccurrences(cadence)
            : RecurringCadenceRules.MinimumOccurrencesForVaryingAmounts(cadence);
        if (occurrences.Count < minimum) return null;

        return new(entries, occurrences, cadence, hasSteadyAmount, RecurringCadenceRules.IsOnSchedule(dates, cadence));
    }

    // A steady amount on schedule is enough on its own. Every other group must make up for what it
    // lacks: it is trusted only when the merchant has few irregular purchases, or, for varying
    // amounts that keep the schedule, when it has repeated twice as often as usually required.
    private static bool HasEnoughEvidence(
        RecurringGroup group,
        List<RecurringGroup> groups,
        List<RecurringEntry> allEntries)
    {
        if (!group.IsOnSchedule)
            return group.HasSteadyAmount && IsMostlyRegularMerchant(group, groups, allEntries);

        return group.HasSteadyAmount
            || group.Occurrences.Count >= RecurringCadenceRules.MinimumOccurrences(group.Cadence) * 2
            || IsMostlyRegularMerchant(group, groups, allEntries);
    }

    // At least 75% of the merchant's purchases belong to this group or to another scheduled group,
    // or all of them together keep the group's schedule (a monthly bill whose amount changes widely).
    private static bool IsMostlyRegularMerchant(
        RecurringGroup group,
        List<RecurringGroup> groups,
        List<RecurringEntry> allEntries)
    {
        var merchant = group.Entries[0].Merchant;
        var purchases = allEntries.Where(x => MerchantSimilarity.IsSameMerchant(merchant, x.Merchant)).ToList();
        var regularEntries = groups
            .Where(x => x == group || x.IsOnSchedule)
            .SelectMany(x => x.Entries)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        if (purchases.Count(regularEntries.Contains) * 4 >= purchases.Count * 3) return true;

        var dates = purchases.Select(x => x.Date.Date).Distinct().Order().ToList();
        return RecurringCadenceRules.DetectFromDates(dates) == group.Cadence
            && RecurringCadenceRules.IsOnSchedule(dates, group.Cadence);
    }

    private static RecurringPattern BuildPattern(RecurringGroup group, DateTime asOf, bool isIncome)
    {
        var name = group.Entries[0].Merchant;
        var occurrences = group.Occurrences;
        var cadence = group.Cadence;
        var referenceAmount = RecurringAmounts.Median(group.Entries.Select(x => x.Amount));
        var last = occurrences[^1];
        var monthlyCost = RecurringCadenceRules.ToMonthly(occurrences.Average(x => x.Amount), cadence);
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
                Cadence = cadence,
                LastChargeDate = last.Date,
                NextExpectedChargeDate = nextCharge,
                LastAmount = Math.Round(last.Amount, 2),
                PreviousAmount = Math.Round(previous.Amount, 2),
                MonthlyCost = monthlyCost,
                AnnualCost = monthlyCost * 12m,
                IsIncome = isIncome,
                Entries = occurrences.SelectMany(x => x.Entries).ToList(),
                Charges = occurrences.Select(x => new RecurringCharge(x.Date, Math.Round(x.Amount, 2))).ToList()
            });
    }

    private sealed record RecurringGroup(
        List<RecurringEntry> Entries,
        List<Occurrence> Occurrences,
        RecurringCadence Cadence,
        bool HasSteadyAmount,
        bool IsOnSchedule);

    private sealed record Occurrence(DateTime Date, decimal Amount, List<RecurringTransactionEntryReference> Entries);
}
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Joins a subscription that changed its price by more than the grouping tolerance. Grouping leaves such a subscription in
/// two clusters: the old price ends and the new one starts where the next charge was expected. A join needs a steady series
/// on schedule and exactly one possible continuation; anything ambiguous stays apart.
/// </summary>
internal static class RecurringPriceChanges
{
    /// <summary>The groups of all clusters, with those that are one subscription at successive prices replaced by the joined group.</summary>
    public static List<RecurringGroup> Join(
        IReadOnlyList<RecurringCluster> clusters,
        SimilarMerchants merchants,
        Func<RecurringGroup, bool> isReported,
        CancellationToken cancellationToken)
    {
        var byMerchant = new SimilarMerchantLookup<RecurringCluster>(merchants);
        foreach (var cluster in clusters) byMerchant.Add(cluster.Merchant, cluster);

        var joined = FindJoined(clusters, byMerchant, merchants, [], isReported, cancellationToken);
        // A subscription can wait for a charge that an earlier one took before the two prices of the later one were joined.
        if (joined.Count > 1) joined = FindJoined(clusters, byMerchant, merchants, joined, isReported, cancellationToken);

        var joinedAt = joined.ToDictionary(x => x.First);
        var used = joined.SelectMany(x => x.Clusters).ToHashSet();
        return clusters
            .Select(x => joinedAt.TryGetValue(x, out var subscription) ? subscription.Group : used.Contains(x) ? null : x.Group)
            .Concat(joined.SelectMany(x => x.LeftOver).Select(x => RecurringGroup.Create(EntriesOf(x))))
            .OfType<RecurringGroup>()
            .ToList();
    }

    /// <param name="expected">Joined subscriptions of an earlier pass; those not reached yet in this one still wait for their charges.</param>
    private static List<JoinedSubscription> FindJoined(
        IReadOnlyList<RecurringCluster> clusters,
        SimilarMerchantLookup<RecurringCluster> byMerchant,
        SimilarMerchants merchants,
        IReadOnlyList<JoinedSubscription> expected,
        Func<RecurringGroup, bool> isReported,
        CancellationToken cancellationToken)
    {
        var joined = new List<JoinedSubscription>();
        var used = new HashSet<RecurringCluster>();
        var visited = new HashSet<RecurringCluster>();

        foreach (var cluster in clusters.OrderBy(x => x.Occurrences[0].Date))
        {
            cancellationToken.ThrowIfCancellationRequested();
            visited.Add(cluster);
            if (used.Contains(cluster) || cluster.Occurrences.Count < 2) continue;

            bool IsSameMerchant(RecurringCluster other) => merchants.AreSame(cluster.Merchant, other.Merchant);
            // The charges of a joined subscription are taken, but it still counts as one that waits for its next charge.
            var sameMerchant = byMerchant.Find(cluster.Merchant).Where(x => !used.Contains(x)).ToList();
            if (sameMerchant.Count < 2) continue;
            var others = new OtherSeries(
                sameMerchant,
                joined.Where(x => IsSameMerchant(x.First)).ToList(),
                expected.Where(x => !visited.Contains(x.First) && IsSameMerchant(x.First)).ToList(),
                isReported);

            if (FollowPrices(cluster, others) is not { Count: > 1 } prices || CreateGroup(prices) is not RecurringGroup group) continue;

            var leftOver = prices
                .GroupBy(x => x.Cluster)
                .Select(x => x.Key.Occurrences.Except(x.SelectMany(price => price.Occurrences)).ToList())
                .ToList();
            joined.Add(new(cluster, group, prices.Select(x => x.Cluster).ToHashSet(), leftOver));
            used.UnionWith(joined[^1].Clusters);
        }

        return joined;
    }

    // Walks the charges in date order. Wherever the expected charge is missing at the current price, looks for it at another one.
    private static List<Price> FollowPrices(RecurringCluster first, OtherSeries others)
    {
        var prices = new List<Price>();
        var (cluster, start) = (first, 0);
        RecurringCadence? cadence = null;

        for (var index = 0; index < cluster.Occurrences.Count; index++)
        {
            var price = new Price(cluster, start, index);
            // Only a series that is trusted on its own can be continued. A price slice already contains
            // whole days in date order, so its entries do not need to be grouped by date again.
            var expectedCadence = cadence
                ?? (RecurringGroup.Create(EntriesOf(price.Occurrences), price.Occurrences) is { HasSteadyAmount: true, IsOnSchedule: true } steady ? steady.Cadence : null);
            if (expectedCadence is not RecurringCadence known || FindNext([.. prices, price], known, others) is not (RecurringCluster, int) change)
                continue;

            cadence = known;
            prices.Add(price);
            (cluster, start) = change;
            index = start - 1;
        }

        if (cadence is not null) prices.Add(new(cluster, start, cluster.Occurrences.Count - 1));
        return prices;
    }

    /// <summary>The charge that continues <paramref name="prices"/> at another price, or null without an unambiguous one.</summary>
    private static (RecurringCluster Cluster, int Index)? FindNext(IReadOnlyList<Price> prices, RecurringCadence cadence, OtherSeries others)
    {
        var current = prices[^1];
        var last = current.Occurrences[^1];
        var own = prices.Select(x => x.Cluster).ToHashSet();
        if (others.OnlyChargeAfter(last.Date, cadence, own) is not (RecurringCluster cluster, int index) || cluster == current.Cluster)
            return null;

        var charge = cluster.Occurrences[index];
        if (!RecurringAmounts.IsPriceChange(last.Amount, charge.Amount) || charge.Entries[0].Currency != last.Entries[0].Currency)
            return null;
        // Charged alongside the current price before: another plan or purchase, not a new price.
        if (cluster.Occurrences.Take(index).Any(x => x.Date >= current.Occurrences[0].Date)) return null;
        // It could as well be the charge another subscription is waiting for.
        if (others.IsAwaited(charge, own, cluster)) return null;

        if (!others.AreRareAtPriceOf(last, prices[0].Occurrences[0].Date, own, prices.Sum(x => x.Occurrences.Count))) return null;

        var following = cluster.Occurrences.Skip(index).ToList();
        if (RecurringCadenceRules.DetectFromDates(following.Select(x => x.Date).ToList()) is RecurringCadence other && other != cadence)
            return null;

        var resumed = current.Cluster.Occurrences.Skip(current.End + 1).FirstOrDefault();
        if (resumed is not null && !IsReturnToOldPrice(resumed, following, cadence, others, own, cluster)) return null;

        return CreateGroup([.. prices, new(cluster, index, cluster.Occurrences.Count - 1)]) is null ? null : (cluster, index);
    }

    // The old price is charged again later. That is a second price change only after the new price was charged at least
    // twice and then ended; otherwise the new amount was a one-off purchase or a second plan.
    private static bool IsReturnToOldPrice(
        RecurringOccurrence resumed,
        List<RecurringOccurrence> following,
        RecurringCadence cadence,
        OtherSeries others,
        HashSet<RecurringCluster> own,
        RecurringCluster cluster) =>
        following.Count >= 2
        && following[^1].Date < resumed.Date
        && RecurringCadenceRules.IsNextCharge(following[^1].Date, resumed.Date, cadence)
        && others.OnlyChargeAfter(following[^1].Date, cadence, [.. own, cluster]) is not null;

    // Null when the prices do not make one steady series on schedule.
    private static RecurringGroup? CreateGroup(IReadOnlyList<Price> prices) =>
        RecurringGroup.Create(EntriesOf(prices.SelectMany(x => x.Occurrences))) is { HasSteadyAmount: true, IsOnSchedule: true } group
            ? group with
            {
                CurrentPriceEntries = EntriesOf(prices[^1].Occurrences),
                PreviousReferenceAmounts = prices
                    .SkipLast(1)
                    .Select(x => RecurringAmounts.Median(EntriesOf(x.Occurrences).Select(entry => entry.Amount)))
                    .ToList()
            }
            : null;

    private static List<RecurringEntry> EntriesOf(IEnumerable<RecurringOccurrence> occurrences) =>
        occurrences.SelectMany(x => x.Entries).ToList();

    /// <summary>Consecutive charges of one cluster, both ends included, as one price of a subscription.</summary>
    private sealed record Price(RecurringCluster Cluster, int Start, int End)
    {
        public IReadOnlyList<RecurringOccurrence> Occurrences { get; } = Cluster.Occurrences.Skip(Start).Take(End - Start + 1).ToList();
    }

    /// <summary>A subscription at successive prices.</summary>
    /// <param name="LeftOver">Per cluster, its charges that are not part of the subscription.</param>
    private sealed record JoinedSubscription(
        RecurringCluster First,
        RecurringGroup Group,
        IReadOnlySet<RecurringCluster> Clusters,
        IReadOnlyList<List<RecurringOccurrence>> LeftOver);

    /// <summary>What else one merchant charges.</summary>
    /// <param name="clusters">Those whose charges can still continue a series.</param>
    /// <param name="joined">Subscriptions already joined, whose charges are taken.</param>
    /// <param name="expected">Subscriptions that will be joined from <paramref name="clusters"/>.</param>
    private sealed class OtherSeries(
        IReadOnlyList<RecurringCluster> clusters,
        IReadOnlyList<JoinedSubscription> joined,
        IReadOnlyList<JoinedSubscription> expected,
        Func<RecurringGroup, bool> isReported)
    {
        private readonly List<RecurringOccurrence> _leftOver = joined.SelectMany(x => x.LeftOver).SelectMany(x => x).ToList();

        private readonly Lazy<HashSet<RecurringCluster>> _reported = new(() =>
            clusters.Where(x => x.Group is RecurringGroup group && isReported(group)).ToHashSet());

        /// <summary>
        /// The merchant's only charge where the one after <paramref name="previous"/> is expected, leaving out charges of
        /// subscriptions that were already running; null when there is none or more than one.
        /// </summary>
        public (RecurringCluster Cluster, int Index)? OnlyChargeAfter(DateTime previous, RecurringCadence cadence, HashSet<RecurringCluster> own)
        {
            var charges = clusters
                .SelectMany(cluster => cluster.Occurrences.Select((charge, index) => (Cluster: cluster, Index: index, charge.Date)))
                .Where(x => RecurringCadenceRules.IsNextCharge(previous, x.Date, cadence))
                .Where(x => own.Contains(x.Cluster) || !IsAlreadyRunning(x.Cluster, x.Index))
                .Take(2)
                .ToList();
            // A charge that a joined subscription left over cannot continue another one, but it makes the choice unclear.
            if (_leftOver.Any(x => RecurringCadenceRules.IsNextCharge(previous, x.Date, cadence))) return null;
            return charges.Count == 1 ? (charges[0].Cluster, charges[0].Index) : null;
        }

        /// <summary>True when another subscription expects its next charge, not yet made, where <paramref name="charge"/> is.</summary>
        public bool IsAwaited(RecurringOccurrence charge, HashSet<RecurringCluster> own, RecurringCluster chargeCluster) =>
            _reported.Value
                .Where(x => !own.Contains(x) && x != chargeCluster)
                .Select(x => x.Group!)
                .Concat(joined.Concat(expected).Select(x => x.Group).Where(isReported))
                .Any(x => x.Occurrences.LastOrDefault(y => y.Date < charge.Date) is RecurringOccurrence last
                    && RecurringCadenceRules.IsNextCharge(last.Date, charge.Date, x.Cadence)
                    && !x.Occurrences.Any(y => y.Date > last.Date && RecurringCadenceRules.IsNextCharge(last.Date, y.Date, x.Cadence)));

        /// <summary>
        /// True when at least 75% of what the merchant charged since <paramref name="since"/>, at an amount that could pass for
        /// a new price of <paramref name="last"/>, was regular. At a shop with more irregular purchases than that, one of them
        /// lands on the expected date of an ended subscription too often.
        /// </summary>
        public bool AreRareAtPriceOf(RecurringOccurrence last, DateTime since, HashSet<RecurringCluster> own, int ownCharges)
        {
            var amounts = clusters
                .Where(x => !own.Contains(x))
                .SelectMany(x => x.Occurrences.Select(charge => (Charge: charge, IsRegular: _reported.Value.Contains(x))))
                .Concat(joined.SelectMany(x => x.Group.Occurrences).Select(charge => (Charge: charge, IsRegular: true)))
                .Concat(_leftOver.Select(charge => (Charge: charge, IsRegular: false)))
                .Where(x => x.Charge.Date >= since && x.Charge.Date <= last.Date)
                .Where(x => RecurringAmounts.AreSimilar(last.Amount, x.Charge.Amount) || RecurringAmounts.IsPriceChange(last.Amount, x.Charge.Amount))
                .ToList();
            var regular = ownCharges + amounts.Count(x => x.IsRegular);
            return regular * 4 >= (ownCharges + amounts.Count) * 3;
        }

        private bool IsAlreadyRunning(RecurringCluster cluster, int index) => index > 0 && _reported.Value.Contains(cluster);
    }
}
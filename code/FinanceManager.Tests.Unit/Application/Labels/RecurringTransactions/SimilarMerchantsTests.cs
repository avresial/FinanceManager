using FinanceManager.Application.Labels.RecurringTransactions;

namespace FinanceManager.Tests.Unit.Application.Labels.RecurringTransactions;

[Trait("Category", "Unit")]
public class SimilarMerchantsTests
{
    [Fact]
    public void EveryPairOfNames_GivesTheAnswerOfTheFullDistanceTable()
    {
        var names = GenerateNames(seed: 1332, count: 150);
        var merchants = new SimilarMerchants(names);
        var (same, different) = (0, 0);

        foreach (var a in names)
            foreach (var b in names)
            {
                var similarity = SimilarityFromFullTable(a, b);

                Assert.Equal(similarity, MerchantSimilarity.Calculate(a, b));
                Assert.True((similarity >= MerchantSimilarity.Threshold) == merchants.AreSame(a, b), $"'{a}' and '{b}'");
                Assert.True((similarity >= MerchantSimilarity.Threshold) == MerchantSimilarity.IsSameMerchant(a, b), $"'{a}' and '{b}'");
                if (merchants.AreSame(a, b)) same++;
                else different++;
            }

        // Both answers were really tested, also between names that are not equal.
        Assert.True(same > 2 * names.Count, $"{same} equal pairs");
        Assert.True(different > names.Count, $"{different} different pairs");
    }

    [Fact]
    public void BitParallelDistance_AgreesWithFullTableAcrossBlockBoundaries()
    {
        const string alphabet = "abbbcc12żł漢字";
        var random = new Random(1507);
        foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 7, 8, 11, 12, 13, 31, 32, 62, 63, 64, 65, 66, 127, 128, 129, 300, 1025 })
        {
            for (var trial = 0; trial < (length > 300 ? 2 : 20); trial++)
            {
                var first = new string([.. Enumerable.Range(0, length).Select(_ => trial == 0 ? 'a' : alphabet[random.Next(alphabet.Length)])]);
                var changes = Enumerable.Range(0, length).OrderBy(_ => random.Next()).ToArray();
                var atThreshold = first.ToCharArray();
                foreach (var position in changes.Take(length / 4))
                    atThreshold[position] = 'π';

                var boundary = new string(atThreshold);
                var overBoundary = length == 0 ? "é" : boundary[..changes[length / 4]] + 'π' + boundary[(changes[length / 4] + 1)..];
                var shifted = first.Length == 0 ? first : first[1..] + '漢';
                var independent = new string([.. Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)])]);
                string[] names = [first, boundary, overBoundary, shifted, independent, first + "ł", ""];
                var comparer = new MerchantNameComparer(names);

                comparer.Select(0);
                for (var j = 0; j < names.Length; j++)
                    Assert.Equal(SimilarityFromFullTable(first, names[j]) >= MerchantSimilarity.Threshold, comparer.IsSameAsSelected(j));

                comparer.Select(3);
                Assert.Equal(SimilarityFromFullTable(shifted, first) >= MerchantSimilarity.Threshold, comparer.IsSameAsSelected(0));
            }
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(17)]
    [InlineData(260)]
    public void DensePrefix_FindsThresholdMatchesWithoutJoiningOutsideNeighbors(int length)
    {
        var suffixLength = length / 4;
        var prefix = new string('a', length - suffixLength);
        var left = prefix + new string('b', suffixLength);
        var right = prefix + new string('c', suffixLength);
        var outside = "d" + left[1..];
        var dense = Enumerable.Range(0, 30)
            .Select(i => prefix + new string((char)('一' + i), suffixLength));
        var unrelated = Enumerable.Range(0, 256).Select(i => $"unrelatednewspapervendor{i:D3}");
        string[] names = [outside, right, .. unrelated, .. dense, left];

        foreach (var ordering in new[] { names, names.Reverse().ToArray() })
        {
            var graph = new SimilarMerchants(ordering);
            Assert.True(graph.AreSame(left, right));
            Assert.True(graph.AreSame(outside, left));
            Assert.False(graph.AreSame(outside, right));

            var lookup = new SimilarMerchantLookup<string>(graph);
            foreach (var name in ordering) lookup.Add(name, name);

            foreach (var merchant in new[] { left, right, outside })
            {
                var expected = ordering.Where(name => MerchantSimilarity.IsSameMerchant(merchant, name)).ToArray();
                Assert.True(graph.KeysSimilarTo(merchant).SetEquals(expected));
                Assert.Equal(expected, lookup.Find(merchant));
            }
        }
    }

    [Fact]
    public void DensePrefixWithoutOutsideNeighbors_FindsEveryMember()
    {
        var dense = Enumerable.Range(0, 256).Select(i => $"airportparkingterminal{i:D4}").ToArray();
        var graph = new SimilarMerchants([.. dense, "unrelated"]);

        foreach (var merchant in dense)
        {
            Assert.True(graph.KeysSimilarTo(merchant).SetEquals(dense));
            Assert.False(graph.AreSame(merchant, "unrelated"));
        }
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(65)]
    public void MixedLengthsAtThreshold_ShareNeighborsAndPreserveBothLookups(int longestLength)
    {
        var allowance = longestLength / 4;
        var prefix = new string('ż', longestLength - allowance - 1) + '漢';
        var dense = Enumerable.Range(0, 32)
            .Select(i => prefix + new string((char)('一' + i), i % 2 == 0 ? 1 : allowance))
            .ToArray();
        var alias = prefix.ToUpperInvariant().Insert(2, " - ");
        var unrelated = Enumerable.Range(0, 223).Select(i => $"unrelatednewspapervendor{i:D3}").ToArray();
        string[] names = [prefix, .. unrelated, .. dense, alias];
        string[] additions = [.. dense.Reverse(), alias, unrelated[0], prefix, dense[0]];
        var graph = new SimilarMerchants(names);

        Assert.Equal(256, names.Select(graph.KeyOf).Distinct().Count());
        Assert.Equal(prefix, graph.KeyOf(alias));
        foreach (var merchant in dense)
            Assert.Same(graph.KeysSimilarTo(prefix), graph.KeysSimilarTo(merchant));

        var ordered = CheckLookupsAgainstOracle(graph, additions);
        Assert.Same(ordered.Find(prefix), ordered.Find(dense[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedLengthsWithOutsideMatches_KeepEachMerchantsOwnNeighbors(bool breaksPrefixProof)
    {
        const string prefix = "merchantname";
        const string left = prefix + "bbbb";
        const string right = prefix + "cccc";
        var outside = "x" + left[1..];
        var dense = Enumerable.Range(0, 30)
            .Select(i => prefix + new string((char)('一' + i), 4));
        var unrelated = Enumerable.Range(0, 256).Select(i => $"unrelatednewspapervendor{i:D3}").ToArray();
        string[] sample = [outside, right, prefix, .. dense, left];
        if (breaksPrefixProof) sample = [.. sample, left + "bbbb"];
        var graph = new SimilarMerchants([.. sample, .. unrelated]);

        Assert.True(graph.AreSame(left, right));
        Assert.True(graph.AreSame(outside, left));
        Assert.False(graph.AreSame(outside, right));
        if (breaksPrefixProof)
        {
            Assert.True(graph.AreSame(sample[^1], left));
            Assert.False(graph.AreSame(sample[^1], prefix));
        }

        CheckLookupsAgainstOracle(graph, sample);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(320)]
    public void Construction_CancelsAfterReadingNamesBeforeComparingThem(int count)
    {
        using var cancellation = new CancellationTokenSource();

        IEnumerable<string> Names()
        {
            for (var i = 0; i < count; i++) yield return $"Airport Parking Terminal {i}";
            cancellation.Cancel();
        }

        var error = Assert.Throws<OperationCanceledException>(() => new SimilarMerchants(Names(), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public void YearlyDetection_ForwardsCancellationEvenWithoutRecentTransactions()
    {
        var asOf = new DateTime(2026, 12, 27);
        RecurringEntry[] older = [new("Alpha Store", asOf.AddMonths(-30), 10m, 1)];
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            RecurringYearlyHistory.DetectCandidates(older, asOf, isIncome: false, "PLN", cancellation.Token));
    }

    [Fact]
    public void Lookup_FindsItemsOfSimilarMerchants_InTheOrderTheyWereAdded()
    {
        string[] names = ["Alpha Store", "Unrelated", "alphastore", "Alpha Storee"];
        var lookup = new SimilarMerchantLookup<int>(new SimilarMerchants(names));
        for (var i = 0; i < names.Length; i++) lookup.Add(names[i], i);

        Assert.Equal([0, 2, 3], lookup.Find("Alpha Storee"));
        Assert.Equal([1], lookup.Find("Unrelated"));
    }

    [Fact]
    public void Lookup_WithoutItemsOfTheMerchant_IsEmpty()
    {
        var lookup = new SimilarMerchantLookup<int>(new SimilarMerchants(["Alpha Store", "Unrelated"]));
        lookup.Add("Alpha Store", 1);

        Assert.Empty(lookup.Find("Unrelated"));
    }

    private static SimilarMerchantLookup<int> CheckLookupsAgainstOracle(SimilarMerchants graph, string[] additions)
    {
        var ordered = new SimilarMerchantLookup<int>(graph);
        var exact = new SimilarMerchantLookup<int>(graph);
        for (var i = 0; i < additions.Length; i++)
        {
            ordered.Add(additions[i], i);
            exact.AddByExactKey(additions[i], i);
        }

        foreach (var merchant in additions.Distinct())
        {
            var matches = Enumerable.Range(0, additions.Length)
                .Where(i => SimilarityFromFullTable(merchant, additions[i]) >= MerchantSimilarity.Threshold)
                .ToArray();
            Assert.Equal(matches, ordered.Find(merchant));

            var expectedBuckets = matches.GroupBy(i => MerchantSimilarity.Normalize(additions[i])).ToArray();
            var actualBuckets = exact.FindSimilarBuckets(merchant).OrderBy(bucket => bucket[0]).ToArray();
            Assert.Equal(expectedBuckets.Length, actualBuckets.Length);
            foreach (var (expected, actual) in expectedBuckets.Zip(actualBuckets))
                Assert.Equal(expected, actual);

            Assert.All(matches, i => Assert.True(graph.AreSame(merchant, additions[i])));
            Assert.All(Enumerable.Range(0, additions.Length).Except(matches),
                i => Assert.False(graph.AreSame(merchant, additions[i])));
        }

        return ordered;
    }

    // Short, long, empty and accented names, most of them a few edits away from an earlier one.
    private static List<string> GenerateNames(int seed, int count)
    {
        const string characters = "abcdeXYZ019Żł -*";
        var random = new Random(seed);
        List<string> names = ["", "--- "];
        while (names.Count < count)
        {
            var name = random.Next(5) == 0
                ? Enumerable.Range(0, random.Next(1, 30)).Select(_ => characters[random.Next(characters.Length)]).ToList()
                : names[random.Next(names.Count)].ToList();
            for (var edits = random.Next(6); edits > 0; edits--)
            {
                var position = random.Next(name.Count + 1);
                if (random.Next(2) == 0 && position < name.Count) name.RemoveAt(position);
                else name.Insert(position, characters[random.Next(characters.Length)]);
            }

            names.Add(string.Concat(name));
        }

        // Exactly at the threshold and one letter past it.
        return [.. names, new string('a', 300), new string('a', 225) + new string('b', 75), new string('a', 224) + new string('b', 76)];
    }

    private static double SimilarityFromFullTable(string a, string b)
    {
        (a, b) = (MerchantSimilarity.Normalize(a), MerchantSimilarity.Normalize(b));
        if (a == b) return 1.0;

        var distances = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
            for (var j = 0; j <= b.Length; j++)
                distances[i, j] = i == 0 || j == 0
                    ? i + j
                    : Math.Min(
                        distances[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1),
                        1 + Math.Min(distances[i - 1, j], distances[i, j - 1]));
        return 1.0 - (double)distances[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }
}
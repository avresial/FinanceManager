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

    [Fact]
    public void Construction_CancelsAfterReadingNamesBeforeComparingThem()
    {
        using var cancellation = new CancellationTokenSource();

        IEnumerable<string> Names()
        {
            yield return "Alpha Store";
            yield return "Alpha Store 2";
            cancellation.Cancel();
        }

        Assert.Throws<OperationCanceledException>(() => new SimilarMerchants(Names(), cancellation.Token));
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
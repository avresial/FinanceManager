using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Benchmarks.Configuration;
using FinanceManager.Benchmarks.Hosting;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace FinanceManager.Benchmarks.RecurringDetection;

/// <summary>
/// Compares subscription detection with the code from before #1332 (<see cref="Baseline"/>): the time it takes, and with
/// <c>--check</c> that the results are identical.
/// </summary>
/// <remarks>
/// Hand-rolled instead of BenchmarkDotNet because one "before" run takes seconds and the two sides have to alternate, so a busy
/// machine affects both.
/// </remarks>
internal static class RecurringDetectionComparison
{
    private const int _checkedHistories = 2_500;

    private delegate List<RecurringPattern> Detector(IReadOnlyList<RecurringEntry> entries, DateTime asOf, bool isIncome, string currency);

    private static readonly Detector _before = Baseline.RecurringYearlyHistory.DetectCandidates;
    private static readonly Detector _after = (entries, asOf, isIncome, currency) =>
        RecurringYearlyHistory.DetectCandidates(entries, asOf, isIncome, currency);

    private static readonly (string Name, Func<int, int, List<RecurringEntry>> Create, (int Entries, int Runs)[] Sizes)[] _histories =
    [
        ("Typical", RecurringHistory.Typical, [(100, 101), (1_000, 7), (1_700, 5), (3_900, 5)]),
        ("Random shopping", RecurringHistory.RandomShopping, [(100, 101), (1_000, 7), (1_700, 5), (3_900, 5)]),
        ("Unique names", RecurringHistory.UniqueNames, [(100, 101), (1_000, 5), (3_900, 3)]),
        ("Look-alike names", RecurringHistory.LookAlikeNames, [(300, 3), (1_000, 1)])
    ];

    public static async Task Run(string[] args)
    {
        if (args.Contains("--check", StringComparer.OrdinalIgnoreCase)) await Check();
        else Measure();
    }

    private static void Measure()
    {
        // Lets the runtime finish optimising both sides before anything is timed.
        for (var seed = 0; seed < 300; seed++) Verify(RecurringHistory.Mixed(seed), RecurringHistory.AsOf, $"seed {seed}");

        Console.WriteLine($"{Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}");
        Console.WriteLine("| History | Transactions | Names | Runs | Before, median (min–max) | After, median (min–max) | Memory before → after | Speed-up |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var (name, create, sizes) in _histories)
            foreach (var (count, runs) in sizes)
            {
                var entries = create(count, 1);
                List<Measurement> before = [], after = [];
                for (var run = 0; run < runs; run++)
                {
                    // Swap the order every run so neither side always goes first.
                    if (run % 2 == 0) before.Add(Time(_before, entries));
                    after.Add(Time(_after, entries));
                    if (run % 2 == 1) before.Add(Time(_before, entries));
                }

                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {name} | {count:N0} | {entries.Select(x => x.Merchant).Distinct().Count():N0} | {runs} | {Times(before)} | {Times(after)} | {Memory(before)} → {Memory(after)} MB | {Median(before) / Median(after):N0}x |"));
            }
    }

    private static async Task Check()
    {
        var (entries, series, joined, older) = (0, 0, 0, 0);
        // Half of the processors, to leave the machine usable.
        Parallel.For(0, _checkedHistories, new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, seed =>
        {
            var history = RecurringHistory.Mixed(seed);
            var found = Verify(history, RecurringHistory.AsOf, $"seed {seed}");
            Interlocked.Add(ref entries, history.Count);
            Interlocked.Add(ref series, found.Count);
            Interlocked.Add(ref joined, found.Count(x => x.PreviousReferenceAmounts.Count > 0));
            Interlocked.Add(ref older, found.Count(x => x.UsesOlderHistory));
        });

        Console.WriteLine($"{_checkedHistories} generated histories with {entries} transactions: identical ({series} series, {joined} with a price change, {older} from older history).");

        foreach (var (name, create, _) in _histories)
            // Look-alike names take the code from before #1332 minutes at 1,000 payments.
            for (var seed = 1; seed <= 3; seed++)
                Verify(create(create == RecurringHistory.LookAlikeNames ? 300 : 1_000, seed), RecurringHistory.AsOf, $"{name}, seed {seed}");
        Verify([], RecurringHistory.AsOf, "empty history");
        Console.WriteLine("The benchmark histories and an empty one: identical.");

        await CheckDemoData();
    }

    private static async Task CheckDemoData()
    {
        var environment = await BenchmarkEnvironment.GetOrCreate();
        using var scope = environment.CreateHostScope();
        var asOf = environment.Scenario.End;
        var candidates = await scope.ServiceProvider.GetRequiredService<ICashTransactionReader>()
            .GetRecurringCandidates(BenchmarkOptions.UserId, RecurringYearlyHistory.LoadFrom(asOf), asOf.AddDays(1));

        var series = 0;
        foreach (var direction in candidates.GroupBy(x => x.ValueChange > 0))
            series += Verify(
                direction.Select(x => new RecurringEntry(x.ContractorDetails ?? x.Description, x.PostingDate, Math.Abs(x.ValueChange), x.EntryId)
                {
                    Currency = x.Currency ?? string.Empty
                }).ToList(),
                asOf,
                "demo data").Count;
        Console.WriteLine($"Demo data with {candidates.Count} transactions: identical ({series} series).");
    }

    /// <summary>
    /// Compares every field of every result, in order, for each currency and for all together, as expenses and as income.
    /// Returns the expenses found per currency.
    /// </summary>
    private static List<RecurringPattern> Verify(List<RecurringEntry> entries, DateTime asOf, string description)
    {
        var found = new List<RecurringPattern>();
        foreach (var isIncome in new[] { false, true })
        {
            _ = Compare(entries, isIncome, string.Empty);
            foreach (var currency in entries.GroupBy(x => x.Currency))
            {
                var results = Compare(currency.ToList(), isIncome, currency.Key);
                if (!isIncome) found.AddRange(results);
            }
        }

        return found;

        List<RecurringPattern> Compare(List<RecurringEntry> analysed, bool isIncome, string currency)
        {
            var expected = _before(analysed, asOf, isIncome, currency);
            var actual = _after(analysed, asOf, isIncome, currency);
            return JsonSerializer.Serialize(expected) == JsonSerializer.Serialize(actual)
                ? actual
                : throw new InvalidOperationException($"Results differ: {description}, currency '{currency}', income {isIncome}.");
        }
    }

    private static Measurement Time(Detector detector, List<RecurringEntry> entries)
    {
        GC.Collect();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        detector(entries, RecurringHistory.AsOf, isIncome: false, string.Empty);
        return new(Stopwatch.GetElapsedTime(started).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
    }

    private static string Times(List<Measurement> runs) => string.Create(CultureInfo.InvariantCulture,
        $"{Median(runs):N1} ms ({runs.Min(x => x.Milliseconds):N1}–{runs.Max(x => x.Milliseconds):N1})");

    private static string Memory(List<Measurement> runs) =>
        (runs[^1].AllocatedBytes / 1_048_576d).ToString("N1", CultureInfo.InvariantCulture);

    // Every number of runs above is odd.
    private static double Median(List<Measurement> runs) => runs.Select(x => x.Milliseconds).Order().ElementAt(runs.Count / 2);

    private sealed record Measurement(double Milliseconds, long AllocatedBytes);
}
using BenchmarkDotNet.Attributes;
using FinanceManager.Benchmarks.Benchmarks;
using FinanceManager.Benchmarks.Configuration;
using FinanceManager.Benchmarks.Validation;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace FinanceManager.Benchmarks.Latency;

/// <summary>
/// Times single requests of the benchmarked calls and reports percentiles over them.
/// </summary>
/// <remarks>
/// BenchmarkDotNet's P95 column is taken over at most ten iteration results per case (for reads, each an
/// average of the requests that fit in 250 ms), so it hides the slow requests. This mode calls the same benchmark
/// methods, one stopwatch sample per request, for response-time objectives.
/// </remarks>
public static class LatencyProbe
{
    private const int _warmUpRequests = 50;
    private const int _warmSamples = 300;
    private const int _coldSamples = 100;
    private const string _writesCategory = "Writes";

    /// <summary>Measures the given categories, or all of them when none is given, and prints one table.</summary>
    public static async Task Run(IReadOnlyCollection<string> categories)
    {
        var cold = BenchmarkOptions.ColdCache;
        var samples = cold ? _coldSamples : _warmSamples;
        var rows = new List<string>();

        foreach (var type in EndpointValidator.DiscoverBenchmarkTypes())
        {
            var category = type.GetCustomAttribute<BenchmarkCategoryAttribute>()!.Categories[0];
            if (categories.Count > 0 && !categories.Contains(category, StringComparer.OrdinalIgnoreCase))
                continue;

            // Every write drops the owner's cached entries, so there is no separate cold case to measure.
            if (cold && category == _writesCategory)
                continue;

            var instance = (ApiBenchmark)Activator.CreateInstance(type)!;
            await instance.GlobalSetup();

            foreach (var method in EndpointValidator.BenchmarkMethods(type))
            {
                var call = method.CreateDelegate<Func<Task<long>>>(instance);
                var label = method.GetCustomAttribute<BenchmarkAttribute>()!.Description;
                var times = await Measure(instance, type, call, samples);
                rows.Add($"| {category} | {label} | {samples} | {Format(Percentile(times, 0.50))} | "
                    + $"{Format(Percentile(times, 0.95))} | {Format(times[^1])} |");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Cache: {(cold ? "cold" : "warm")}, {_warmUpRequests} unmeasured requests per case, times in ms.");
        Console.WriteLine();
        Console.WriteLine("| Group | Call | Requests | Median | P95 | Max |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|");
        rows.ForEach(Console.WriteLine);
    }

    private static async Task<double[]> Measure(ApiBenchmark instance, Type type, Func<Task<long>> call, int samples)
    {
        // Garbage left by the previous case must not be collected inside this one's samples.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var times = new double[samples];

        for (var request = -_warmUpRequests; request < samples; request++)
        {
            var started = Stopwatch.GetTimestamp();
            await call();
            var elapsed = Stopwatch.GetElapsedTime(started);

            // Untimed, and after every request: a write benchmark must always append to the same data.
            EndpointValidator.RunIterationCleanup(instance, type);

            if (request >= 0)
                times[request] = elapsed.TotalMilliseconds;
        }

        Array.Sort(times);
        return times;
    }

    /// <summary>Nearest-rank percentile: the smallest sample that at least that share of samples does not exceed.</summary>
    private static double Percentile(double[] sorted, double share) => sorted[(int)Math.Ceiling(share * sorted.Length) - 1];

    private static string Format(double milliseconds) => milliseconds.ToString("F2", CultureInfo.InvariantCulture);
}
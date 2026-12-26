using BenchmarkDotNet.Running;
using FinanceManager.Benchmarks.Configuration;
using FinanceManager.Benchmarks.Latency;
using FinanceManager.Benchmarks.Postgres;
using FinanceManager.Benchmarks.RecurringDetection;
using FinanceManager.Benchmarks.Validation;

namespace FinanceManager.Benchmarks;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Contains("--validate-long-bond", StringComparer.OrdinalIgnoreCase))
                return await LongBondFixtureValidator.Run(args) ? 0 : 1;

            if (args.Contains("--apply-rules", StringComparer.OrdinalIgnoreCase))
            {
                await ApplyRulesComparison.Run(args);
                return 0;
            }

            if (args.Contains("--recurring-detection", StringComparer.OrdinalIgnoreCase))
            {
                await RecurringDetectionComparison.Run(args);
                return 0;
            }

            if (args.Contains("--imports", StringComparer.OrdinalIgnoreCase))
            {
                await ImportComparison.Run();
                return 0;
            }

            if (args.Contains("--validate", StringComparer.OrdinalIgnoreCase))
                return await EndpointValidator.Run() ? 0 : 1;

            if (args.Contains("--latency", StringComparer.OrdinalIgnoreCase))
            {
                await LatencyProbe.Run([.. args.Where(arg => !arg.StartsWith('-'))]);
                return 0;
            }

            BenchmarkSwitcher
                .FromAssembly(typeof(Program).Assembly)
                .Run(WithDefaultFilter(args), BenchmarkConfig.Create());

            return 0;
        }
        finally
        {
            // Releases the API host and deletes this run's working copy of the database. With the
            // in-process toolchain the benchmarks ran here, so there is a real environment to tear down.
            Hosting.BenchmarkEnvironment.Shutdown();
        }
    }

    /// <summary>
    /// Runs the whole suite when no filter was given, instead of dropping into BenchmarkDotNet's
    /// interactive picker — a benchmark run started from CI or a background shell has nobody to answer it.
    /// </summary>
    private static string[] WithDefaultFilter(string[] args) =>
        args.Any(arg => arg.Equals("--filter", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("-f", StringComparison.Ordinal))
            ? args
            : [.. args, "--filter", "*"];
}
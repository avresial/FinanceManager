using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Benchmarks.Configuration;
using FinanceManager.Benchmarks.Hosting;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>
/// Times the cash and the investment CSV import on PostgreSQL with the previous small saves and with batched saves.
/// </summary>
/// <remarks>
/// Runs the import services the way the background jobs do, one scope per import, because the jobs themselves are asynchronous.
/// Hand-rolled for the reasons given at <see cref="ApplyRulesComparison"/>.
/// </remarks>
internal static class ImportComparison
{
    private static readonly (int Rows, int Iterations)[] _cashSizes = [(30, 15), (300, 11), (3_000, 5), (10_000, 3)];
    private static readonly (int Rows, int Iterations)[] _tradeSizes = [(5, 15), (50, 11), (300, 5), (1_000, 3)];

    public static async Task Run()
    {
        await using var server = await PostgresContainer.Start();
        using var before = CreateHost(server, services => services
            .AddScoped<ITransactionEntryRepository<CashEntry>, PerDaySaveRepository>()
            .AddScoped<InvestmentTransactionService>()
            .AddScoped<IInvestmentTransactionService, PerTradeSaveService>());
        using var after = CreateHost(server);

        using var scope = after.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await context.Database.MigrateAsync();
        // Materialises the default currencies outside the measured imports.
        _ = await context.Currencies.CountAsync();
        var dataset = new ImportDataset(server, DateTime.UtcNow);
        await dataset.Create(context);

        Console.WriteLine($"{await server.Scalar("SELECT version()")}, {Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}");
        Console.WriteLine("| Import | Rows | Saved | Runs | Before median (min–max) | After median (min–max) | Before memory | After memory | Before commands | After commands | Speed-up |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var (rows, iterations) in _cashSizes)
        {
            var file = await dataset.CreateCashFile(context, rows);
            await Compare("Cash", rows, iterations, async services =>
            {
                var result = await services.GetRequiredService<ICashImportService>()
                    .ImportOwnerEntries(BenchmarkOptions.UserId, ImportDataset.CurrencyId, file, CancellationToken.None);
                return (result.Imported, result.Failed, JsonSerializer.Serialize(result));
            });
        }

        foreach (var (rows, iterations) in _tradeSizes)
        {
            var file = await dataset.CreateTradesFile(context, rows);
            await Compare("Investments", rows, iterations, async services =>
            {
                var result = await services.GetRequiredService<InvestmentTradeImportService>()
                    .ImportAsync(BenchmarkOptions.UserId, file, CancellationToken.None);
                return (result.Imported, result.Failed, JsonSerializer.Serialize(result));
            });
        }

        async Task Compare(string name, int rows, int iterations, Func<IServiceProvider, Task<(int Imported, int Failed, string Result)>> import)
        {
            // The first import on each side is a warm-up, and also establishes the result every other run must reproduce.
            var expected = await Execute(before);
            await Verify(after);

            List<Measurement> beforeRuns = [], afterRuns = [];
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                // Swap the order every iteration so neither side always runs first.
                if (iteration % 2 == 0) beforeRuns.Add(await Verify(before));
                afterRuns.Add(await Verify(after));
                if (iteration % 2 != 0) beforeRuns.Add(await Verify(before));
            }

            var (beforeCommands, afterCommands) = (await CountCommands(before), await CountCommands(after));
            var (beforeTimes, afterTimes) = (Sorted(beforeRuns, run => run.Milliseconds), Sorted(afterRuns, run => run.Milliseconds));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {name} | {rows:N0} | {expected.Imported:N0} | {iterations} | {Times(beforeTimes)} | {Times(afterTimes)} | {Memory(beforeRuns)} | {Memory(afterRuns)} | {beforeCommands:N0} | {afterCommands:N0} | {Median(beforeTimes) / Median(afterTimes):F1}x |"));

            async Task<Measurement> Verify(BenchmarkApiHost host)
            {
                var actual = await Execute(host);
                return (actual.Result, actual.Fingerprint) == (expected.Result, expected.Fingerprint)
                    ? actual
                    : throw new InvalidOperationException($"Results differ: {expected} but {actual}.");
            }

            async Task<Measurement> Execute(BenchmarkApiHost host)
            {
                await dataset.Restore();
                GC.Collect();
                GC.WaitForPendingFinalizers();

                using var importScope = host.Services.CreateScope();
                var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
                var stopwatch = Stopwatch.StartNew();
                var (imported, failed, result) = await import(importScope.ServiceProvider);
                stopwatch.Stop();
                var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
                if (failed != 0) throw new InvalidOperationException($"{failed} rows failed: {result}");
                return new(stopwatch.Elapsed.TotalMilliseconds, allocated, imported, result, await dataset.Fingerprint());
            }

            async Task<int> CountCommands(BenchmarkApiHost host)
            {
                await dataset.Restore();
                using var counter = new DatabaseCommandCounter();
                using var importScope = host.Services.CreateScope();
                await import(importScope.ServiceProvider);
                return counter.Count;
            }
        }
    }

    private static BenchmarkApiHost CreateHost(PostgresContainer server, Action<IServiceCollection>? configure = null) =>
        new(server.ConnectionString, usePostgres: true, services =>
        {
            services.RemoveAll<IInvestmentInstrumentDiscoveryService>();
            services.AddSingleton<IInvestmentInstrumentDiscoveryService, OfflineInstrumentDiscoveryService>();
            configure?.Invoke(services);
        });

    private static List<double> Sorted(List<Measurement> runs, Func<Measurement, double> value) => [.. runs.Select(value).Order()];

    private static string Times(List<double> sorted) =>
        string.Create(CultureInfo.InvariantCulture, $"{Median(sorted):N0} ms ({sorted[0]:N0}–{sorted[^1]:N0})");

    private static string Memory(List<Measurement> runs) =>
        string.Create(CultureInfo.InvariantCulture, $"{Median(Sorted(runs, run => run.AllocatedBytes / 1_048_576d)):N1} MB");

    // Every size runs an odd number of times.
    private static double Median(List<double> sorted) => sorted[sorted.Count / 2];

    private sealed record Measurement(double Milliseconds, long AllocatedBytes, int Imported, string Result, string Fingerprint);
}
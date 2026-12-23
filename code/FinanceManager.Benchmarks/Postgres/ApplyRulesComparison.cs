using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Benchmarks.Configuration;
using FinanceManager.Benchmarks.Hosting;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>
/// Times the whole <c>POST api/TransactionRules/apply</c> request on PostgreSQL with per-entry and with batched saves.
/// </summary>
/// <remarks>
/// Hand-rolled instead of BenchmarkDotNet because one "before" request takes seconds to minutes, the rows must be restored
/// before every single request, and the two sides have to alternate so a busy machine affects both.
/// </remarks>
internal static class ApplyRulesComparison
{
    private const string _route = "api/TransactionRules/apply";

    private static readonly (int Entries, int MatchingPercent, int Iterations)[] _sizes =
        [(250, 50, 15), (500, 50, 15), (3_000, 50, 9), (10_000, 50, 5)];

    // How the gain depends on how much of a typical history the rules change.
    private static readonly (int Entries, int MatchingPercent, int Iterations)[] _shares =
        [(3_000, 0, 9), (3_000, 5, 9), (3_000, 25, 5), (3_000, 100, 5)];

    public static async Task Run(string[] args)
    {
        await using var server = await PostgresContainer.Start();
        var clock = new FixedDateTimeProvider(DateTime.UtcNow);
        using var beforeHost = new BenchmarkApiHost(server.ConnectionString, usePostgres: true, services => services
            .AddSingleton<IDateTimeProvider>(clock)
            .AddScoped<ITransactionEntryRepository<CashEntry>, PerEntryUpdateRepository>());
        using var afterHost = new BenchmarkApiHost(server.ConnectionString, usePostgres: true, services => services
            .AddSingleton<IDateTimeProvider>(clock));
        using var before = CreateClient(beforeHost);
        using var after = CreateClient(afterHost);

        using var scope = afterHost.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await context.Database.MigrateAsync();
        // Materialises the default currencies outside the measured requests.
        _ = await context.Currencies.CountAsync();
        var dataset = new ApplyRulesDataset(server, clock.UtcNow);

        Console.WriteLine($"{await server.Scalar("SELECT version()")}, {Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}");
        Console.WriteLine("| Entries | Changed | Runs | Before median (min–max) | After median (min–max) | Before memory | After memory | Before commands | After commands | Speed-up | Speed-up per pair (min–max) |");
        Console.WriteLine("|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        // "--entries 500" repeats a single size.
        var only = args.SkipWhile(arg => arg != "--entries").Skip(1).Take(1).Select(int.Parse).FirstOrDefault();
        foreach (var (entries, matchingPercent, iterations) in (args.Contains("--shares") ? _shares : _sizes).Where(x => only is 0 || x.Entries == only))
        {
            await dataset.Create(context, entries, matchingPercent);
            // The first request on each side is a warm-up, and also establishes the result every other run must reproduce.
            var expected = await Execute(dataset, before);
            await Verify(expected, dataset, after);

            List<Measurement> beforeRuns = [], afterRuns = [];
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                // Swap the order every iteration so neither side always runs first.
                if (iteration % 2 == 0)
                {
                    beforeRuns.Add(await Verify(expected, dataset, before));
                    afterRuns.Add(await Verify(expected, dataset, after));
                }
                else
                {
                    afterRuns.Add(await Verify(expected, dataset, after));
                    beforeRuns.Add(await Verify(expected, dataset, before));
                }
            }

            Report(entries, expected, beforeRuns, afterRuns, await CountCommands(dataset, before), await CountCommands(dataset, after));
        }
    }

    private static async Task<Measurement> Verify(Measurement expected, ApplyRulesDataset dataset, HttpClient client)
    {
        var actual = await Execute(dataset, client);
        return (actual.Response, actual.Fingerprint) == (expected.Response, expected.Fingerprint)
            ? actual
            : throw new InvalidOperationException($"Results differ: {expected} but {actual}.");
    }

    private static async Task<Measurement> Execute(ApplyRulesDataset dataset, HttpClient client)
    {
        await dataset.Restore();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        using var response = await client.PostAsJsonAsync(_route, new ApplyTransactionRules(Confirmed: true));
        var body = await response.Content.ReadAsStringAsync();
        stopwatch.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

        response.EnsureSuccessStatusCode();
        return new(stopwatch.Elapsed.TotalMilliseconds, allocated, body, await dataset.Fingerprint());
    }

    private static async Task<int> CountCommands(ApplyRulesDataset dataset, HttpClient client)
    {
        await dataset.Restore();
        using var counter = new DatabaseCommandCounter();
        using var response = await client.PostAsJsonAsync(_route, new ApplyTransactionRules(Confirmed: true));
        response.EnsureSuccessStatusCode();
        return counter.Count;
    }

    private static HttpClient CreateClient(BenchmarkApiHost host)
    {
        var client = host.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(10);
        using var scope = host.Services.CreateScope();
        var token = scope.ServiceProvider.GetRequiredService<JwtTokenGenerator>()
            .GenerateToken(BenchmarkOptions.UserName, BenchmarkOptions.UserId, UserRole.User);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return client;
    }

    private static void Report(int entries, Measurement expected, List<Measurement> before, List<Measurement> after, int beforeCommands, int afterCommands)
    {
        var updated = System.Text.Json.JsonDocument.Parse(expected.Response).RootElement.GetProperty("updated").GetInt32();
        // Runs next to each other in time share whatever else the machine was doing, so their ratio is steadier than the times.
        var pairs = before.Zip(after, (first, second) => first.Milliseconds / second.Milliseconds).ToList();
        var beforeTimes = before.Select(run => run.Milliseconds).Order().ToList();
        var afterTimes = after.Select(run => run.Milliseconds).Order().ToList();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {entries:N0} | {updated:N0} | {before.Count} | {Times(beforeTimes)} | {Times(afterTimes)} | {Memory(before)} | {Memory(after)} | {beforeCommands:N0} | {afterCommands:N0} | {Median(beforeTimes) / Median(afterTimes):F1}x | {pairs.Min():F1}x–{pairs.Max():F1}x |"));
    }

    private static string Times(List<double> sorted) =>
        string.Create(CultureInfo.InvariantCulture, $"{Median(sorted):N0} ms ({sorted[0]:N0}–{sorted[^1]:N0})");

    private static string Memory(List<Measurement> runs) =>
        string.Create(CultureInfo.InvariantCulture, $"{Median([.. runs.Select(run => run.AllocatedBytes / 1_048_576d).Order()]):N1} MB");

    private static double Median(List<double> sorted) =>
        sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

    private sealed record Measurement(double Milliseconds, long AllocatedBytes, string Response, string Fingerprint);
}
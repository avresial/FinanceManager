using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class ExchangeRateConcurrentWriteTests
{
    private static readonly DateTime _start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task OverlappingWritersAllSucceed_AndOtherFailuresStillSurface(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), $"Docker is required for the {provider} exchange rate test.");
        var name = $"fm-rate-writes-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            var postgres = provider == "PostgreSql";
            if (postgres)
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(name, ct));
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(name, ct));
            var options = builder.Options;
            await using var context = new AppDbContext(options);
            await context.Database.EnsureCreatedAsync(ct);

            // Another writer stores the oldest date still missing before each of the first three saves.
            var overlapping = new DbContextOptionsBuilder<AppDbContext>(options)
                .AddInterceptors(new OverlappingWriter(options, 3))
                .Options;
            await using (var writer = new AppDbContext(overlapping))
                Assert.Equal(7, await new ExchangeRateRepository(writer).AddRange("EUR", "PLN", Rates(0, 10, 4m), ct));
            Assert.Equal(10, await context.ExchangeRates.CountAsync(ct));

            // A stored rate keeps its value.
            Assert.Equal(1, await new ExchangeRateRepository(context).AddRange("EUR", "PLN", Rates(0, 11, 5m), ct));
            Assert.Equal(9m, await context.ExchangeRates.Where(x => x.Date == _start).Select(x => x.Rate).SingleAsync(ct));
            Assert.Equal(1, await context.ExchangeRates.CountAsync(x => x.Rate == 5m, ct));

            // Real overlapping writers, each with its own dates in its own order.
            await Task.WhenAll(Enumerable.Range(0, 20).Select(async writer =>
            {
                await using var own = new AppDbContext(options);
                var rates = Rates(writer * 10, 400, 4m);
                if (writer % 2 == 1) rates.Reverse();
                await new ExchangeRateRepository(own).AddRange("USD", "PLN", rates, ct);
            }));
            Assert.Equal(590, await context.ExchangeRates.CountAsync(x => x.FromCurrency == "USD", ct));

            // A failure that no other writer explains is not swallowed.
            await Assert.ThrowsAsync<DbUpdateException>(
                () => new ExchangeRateRepository(context).AddRange("GBP", "PLN", Rates(0, 3, 100_000_000_000m), ct));

            // Neither a cancellation nor a lost connection during the write leaves part of the batch behind.
            await using var blocker = new AppDbContext(options);
            await using (await blocker.Database.BeginTransactionAsync(ct))
            {
                await new ExchangeRateRepository(blocker).AddRange("CHF", "PLN", Rates(5, 1, 1m), ct);

                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                await using var cancelled = new AppDbContext(options);
                var write = new ExchangeRateRepository(cancelled).AddRange("CHF", "PLN", Rates(0, 10, 4m), cancellation.Token);
                await WaitForBlockedSession(context, postgres, ct);
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);

                await using var dropped = new AppDbContext(options);
                write = new ExchangeRateRepository(dropped).AddRange("CHF", "PLN", Rates(0, 10, 4m), ct);
                var session = await WaitForBlockedSession(context, postgres, ct);
                await context.Database.ExecuteSqlRawAsync(postgres ? $"SELECT pg_terminate_backend({session})" : $"KILL {session}", ct);
                await Assert.ThrowsAnyAsync<Exception>(() => write);
            }

            Assert.False(await context.ExchangeRates.AnyAsync(x => x.FromCurrency == "CHF", ct));
            Assert.Equal(10, await new ExchangeRateRepository(context).AddRange("CHF", "PLN", Rates(0, 10, 4m), ct));
        }
        finally
        {
            await DisposableDatabaseServer.Remove(name);
        }
    }

    private static List<(DateTime Date, decimal Rate)> Rates(int from, int count, decimal rate) =>
        [.. Enumerable.Range(from, count).Select(day => (_start.AddDays(day), rate))];

    private static async Task<int> WaitForBlockedSession(AppDbContext context, bool postgres, CancellationToken ct)
    {
        var sql = postgres
            ? "SELECT pid AS \"Value\" FROM pg_stat_activity WHERE wait_event_type = 'Lock'"
            : "SELECT CAST(session_id AS int) AS Value FROM sys.dm_exec_requests WHERE blocking_session_id <> 0";
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var sessions = await context.Database.SqlQueryRaw<int>(sql).ToListAsync(ct);
            if (sessions.Count > 0) return sessions[0];
            await Task.Delay(50, ct);
        }

        throw new InvalidOperationException("The write never waited for the open transaction.");
    }

    private sealed class OverlappingWriter(DbContextOptions<AppDbContext> options, int times) : SaveChangesInterceptor
    {
        private int _remaining = times;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_remaining-- > 0)
            {
                var oldest = eventData.Context!.ChangeTracker.Entries<ExchangeRate>()
                    .Where(entry => entry.State == EntityState.Added)
                    .MinBy(entry => entry.Entity.Date)!.Entity;
                await using var other = new AppDbContext(options);
                other.ExchangeRates.Add(new ExchangeRate
                {
                    FromCurrency = oldest.FromCurrency,
                    ToCurrency = oldest.ToCurrency,
                    Date = oldest.Date,
                    Rate = 9m
                });
                await other.SaveChangesAsync(cancellationToken);
            }

            return result;
        }
    }
}
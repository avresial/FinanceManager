using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Shared;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Npgsql;
using System.Data.Common;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// The running totals behind the Transactions feed's balance and position columns, on every provider: the sum over the owner's entries
/// in the same partition ordered at or before each entry (posting date, then entry id), never over other partitions or owners.
/// PostgreSQL also runs in Docker. <c>FM_SEARCH_{PROVIDER}_CONNECTION</c> selects an external test server.
/// </summary>
[Trait("Category", "Integration")]
public class OwnerRunningTotalsTests
{
    private const int _owner = 5;
    private const int _other = 6;
    private static readonly DateTime _day = new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("InMemory", 0)]
    [InlineData("Sqlite", 0)]
    [InlineData("PostgreSql", 0)]
    [InlineData("PostgreSql", 257)]
    [InlineData("SqlServer", 0)]
    public async Task ItemsPage_OmitsOnlyTotalsWhoseEntryChangedBetweenReads(string provider, int hiddenRows)
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new HistoryCommands();
        await using var database = await RunningTotalsDatabase.Create(provider, commands);
        var context = database.Context;
        var date = _day.AddTicks(1234567);
        var cashRows = Enumerable.Range(1, 5).Select(id => Cash(id, _owner, 0, date.AddHours(id), id)).ToArray();
        var bondRows = Enumerable.Range(1, 5).Select(id => Bond(id, _owner, 7, date.AddHours(id), id)).ToArray();
        foreach (var row in cashRows) row.Description = "visible";
        foreach (var row in bondRows) row.Description = "visible";
        context.CurrencyEntries.AddRange(cashRows);
        context.BondEntries.AddRange(bondRows);
        for (var i = 0; i < hiddenRows; i++)
        {
            context.CurrencyEntries.Add(Cash(100 + i, _owner, 0, date.AddHours(2), 1));
            context.BondEntries.Add(Bond(100 + i, _owner, 7, date.AddHours(2), 1));
        }
        await context.SaveChangesAsync(ct);

        var repository = new CashTransactionRepository(context);
        var cash = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        cash.Setup(r => r.GetHistory(_owner, It.IsAny<OwnerHistoryQuery>(), ct))
            .Returns((int owner, OwnerHistoryQuery query, CancellationToken token) => repository.GetHistory(owner, query, token));
        // Both page projections are materialized before the first total is requested.
        cash.Setup(r => r.GetBalancesAfter(_owner, It.IsAny<IReadOnlyCollection<long>>(), ct))
            .Returns(async (int owner, IReadOnlyCollection<long> ids, CancellationToken token) =>
            {
                cashRows[1].PostingDate = bondRows[1].PostingDate = date.AddMinutes(210);
                cashRows[2].CurrencyId = 1;
                bondRows[2].BondDetailsId = 8;
                cashRows[3].ValueChange = bondRows[3].ValueChange = -4;
                await context.SaveChangesAsync(token);
                return await repository.GetBalancesAfter(owner, ids, token);
            });
        var service = new TransactionLogService(cash.Object, new BondTransactionRepository(context),
            Mock.Of<IInvestmentTransactionRepository>(), Mock.Of<IDividendPaymentRepository>());
        var query = new TransactionLogQuery(_day, _day.AddDays(1), Kinds: [TransactionKind.Cash, TransactionKind.Bond], Search: "visible");
        var page = await service.GetItemsPage(_owner, query with { IncludeRunningTotals = true }, ct);

        Assert.Equal(hiddenRows > 0 ? 2 : 0, commands.OverflowCount);
        decimal?[] expected = [4 + hiddenRows, null, null, null, 1];
        Assert.Equal(expected, page.Items.OfType<CurrencyTransactionLogItem>().Select(row => row.BalanceAfter));
        Assert.Equal(expected, page.Items.OfType<BondTransactionLogItem>().Select(row => row.PositionAfter));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Cash_GetBalancesAfter_SumsThePartitionUpToEachEntry_WithIdsBreakingTies(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await RunningTotalsDatabase.Create(provider);
        var context = database.Context;
        context.CurrencyEntries.AddRange(
            Cash(1, _owner, 0, _day, 100),
            Cash(2, _owner, 0, _day.AddHours(1), -30),
            Cash(3, _owner, 0, _day.AddHours(1), 5),
            Cash(4, _owner, 1, _day, 7),
            Cash(5, _owner, 0, _day.AddDays(1), -20),
            Cash(6, _other, 0, _day, 1000));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var balances = await new CashTransactionRepository(context).GetBalancesAfter(_owner, [5, 3, 2, 4, 6, 404, 3], ct);

        // Entry 6 belongs to someone else and 404 does not exist, so neither is answered; duplicates count once.
        Assert.Equal(new Dictionary<long, decimal> { [2] = 70, [3] = 75, [4] = 7, [5] = 55 }, balances.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value.Total));
        Assert.Empty(await new CashTransactionRepository(context).GetBalancesAfter(_owner, [], ct));
        // Entries 2 and 5 are not adjacent: entry 3 between them is walked but not answered.
        var sparse = await new CashTransactionRepository(context).GetBalancesAfter(_owner, [5, 2], ct);
        Assert.Equal(new Dictionary<long, decimal> { [2] = 70, [5] = 55 }, sparse.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value.Total));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Bond_GetPositionsAfter_SumsTheDefinitionUpToEachEntry_WithIdsBreakingTies(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await RunningTotalsDatabase.Create(provider);
        var context = database.Context;
        // Definitions share the default currency instance, so only one is tracked; foreign keys are off, so definition 8 needs no row.
        context.Set<BondDetails>().Add(Definition(7));
        context.BondEntries.AddRange(
            Bond(1, _owner, 7, _day, 15),
            Bond(2, _owner, 7, _day.AddHours(2), 3),
            Bond(3, _owner, 7, _day.AddHours(2), -5),
            Bond(4, _owner, 8, _day.AddHours(1), 40),
            Bond(5, _other, 7, _day, 900));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var positions = await new BondTransactionRepository(context).GetPositionsAfter(_owner, [1, 2, 3, 4, 5], ct);

        Assert.Equal(new Dictionary<long, decimal> { [1] = 15, [2] = 18, [3] = 13, [4] = 40 }, positions.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value.Total));
        // Alone on the page, entry 3 still counts entry 2, which shares its posting date and has the lower id.
        var single = await new BondTransactionRepository(context).GetPositionsAfter(_owner, [3], ct);
        Assert.Equal(new OwnerRunningTotal(7, _day.AddHours(2), -5, 13), Assert.Single(single).Value);
        Assert.True(single.ContainsKey(3));
    }

    [Theory]
    [InlineData(256, false)]
    [InlineData(257, true)]
    public async Task PostgreSql_BoundsSameTimestampSpans_AndKeepsOtherPartitionsIndependent(int count, bool overflows)
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new HistoryCommands();
        await using var database = await RunningTotalsDatabase.Create("PostgreSql", commands);
        var context = database.Context;
        const long first = 4_000_000_000;
        var last = first + count - 1;
        var middle = first + 128;
        var earliest = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        context.CurrencyEntries.AddRange(Enumerable.Range(0, count).Select(i => Cash(first + i, _owner, 0, _day, -0.07m)));
        context.CurrencyEntries.AddRange(
            Cash(long.MinValue, _owner, 0, earliest, 0.01m),
            Cash(last + 1, _owner, 0, _day.AddDays(-1), 9_999_999_999_999_999.99m),
            Cash(last + 2, _owner, 0, _day, -5m),
            Cash(last + 3, _owner, 1, _day, 10.11m),
            Cash(last + 4, _other, 0, _day, 700m));
        context.BondEntries.AddRange(Enumerable.Range(0, count).Select(i => Bond(first + i, _owner, 7, _day, 0.03m)));
        context.BondEntries.AddRange(
            Bond(long.MinValue, _owner, 7, earliest, 0.01m),
            Bond(last + 1, _owner, 7, _day.AddDays(-1), -0.02m),
            Bond(last + 2, _owner, 7, _day, 12m),
            Bond(last + 3, _owner, 8, _day, -10.11m),
            Bond(last + 4, _other, 7, _day, 42m));
        await context.SaveChangesAsync(ct);

        long[] targets = [last, middle, first, last + 3, last + 4, last, 404];
        var cash = await new CashTransactionRepository(context).GetBalancesAfter(_owner, targets, ct);
        var bonds = await new BondTransactionRepository(context).GetPositionsAfter(_owner, targets, ct);
        const decimal opening = 10_000_000_000_000_000m;
        Assert.Equal(4, cash.Count);
        Assert.Equal(opening - 0.07m, cash[first].Total);
        Assert.Equal(opening - 129 * 0.07m, cash[middle].Total);
        Assert.Equal(opening - count * 0.07m, cash[last].Total);
        Assert.Equal(10.11m, cash[last + 3].Total);
        Assert.Equal(4, bonds.Count);
        Assert.Equal(0.02m, bonds[first].Total);
        Assert.Equal(129 * 0.03m - 0.01m, bonds[middle].Total);
        Assert.Equal(count * 0.03m - 0.01m, bonds[last].Total);
        Assert.Equal(-10.11m, bonds[last + 3].Total);
        Assert.Equal(4, commands.SpanCount);
        Assert.Equal(overflows ? 2 : 0, commands.OverflowCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PostgreSql_ConcurrentBackdatedChanges_UseOneSnapshotPerCalculation(bool overflow, bool pauseOverflow)
    {
        var testCancellation = TestContext.Current.CancellationToken;
        var commands = new HistoryCommands();
        await using var database = await RunningTotalsDatabase.Create("PostgreSql", commands);
        await SeedConcurrentCash(database.Context, overflow, testCancellation);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await using var writer = await OpenWriter(database.Context, ct);
        await using var transaction = await writer.BeginTransactionAsync(ct);
        await using var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1)", writer, transaction);
        await lockCommand.ExecuteNonQueryAsync(ct);
        commands.PauseOnOverflow = pauseOverflow;
        var repository = new CashTransactionRepository(database.Context);
        var pending = repository.GetBalancesAfter(_owner, [2, 300], ct);
        await WaitForBlockedStatement(commands, writer, ct);

        // Move one row from the span to the prefix and insert a backdated row in the span.
        await using var mutation = new NpgsqlCommand("""
            SET LOCAL session_replication_role = replica;
            UPDATE "CurrencyEntries" SET "PostingDate" = @prefix WHERE "EntryId" = 3;
            INSERT INTO "CurrencyEntries" ("EntryId", "UserId", "CurrencyId", "PostingDate", "ValueChange", "Description")
            SELECT 301, "UserId", "CurrencyId", @inside, 11.02, "Description"
            FROM "CurrencyEntries" WHERE "EntryId" = 2;
            """, writer, transaction);
        mutation.Parameters.AddWithValue("prefix", _day.AddDays(-2));
        mutation.Parameters.AddWithValue("inside", _day.AddHours(1));
        await mutation.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);

        var current = await pending;
        var oldLast = overflow ? 269.07m : 15.07m;
        // Overflow re-reads both targets and gaps after the probe. A statement that had already
        // started uses its original snapshot for every part of the calculation.
        var seesWrite = overflow && !pauseOverflow;
        Assert.Equal(seesWrite ? 12.06m : 9.03m, current[2].Total);
        Assert.Equal(oldLast + (seesWrite ? 11.02m : 0m), current[300].Total);
        var refreshed = await repository.GetBalancesAfter(_owner, [2, 300], ct);
        Assert.Equal(12.06m, refreshed[2].Total);
        Assert.Equal(oldLast + 11.02m, refreshed[300].Total);
    }

    [Theory]
    [InlineData(false, -1, 0)]
    [InlineData(false, 25, 0)]
    [InlineData(false, 0, 1)]
    [InlineData(false, 1, 0)]
    [InlineData(true, -1, 0)]
    [InlineData(true, 25, 0)]
    [InlineData(true, 0, 1)]
    [InlineData(true, 1, 0)]
    public async Task PostgreSql_TargetMovesAfterDiscovery_MatchesLegacySpan(bool overflow, int hours, int currency)
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new HistoryCommands();
        await using var database = await RunningTotalsDatabase.Create("PostgreSql", commands);
        var context = database.Context;
        await SeedConcurrentCash(context, overflow, ct);
        // Keep the remaining span above the limit when the first target moves outside it.
        context.CurrencyEntries.AddRange(Cash(298, _owner, 0, _day, 1m), Cash(400, _owner, 1, _day, 2m));
        await context.SaveChangesAsync(ct);

        await using var writer = await OpenWriter(context, ct);
        await using var disableConstraints = new NpgsqlCommand("SET session_replication_role = replica", writer);
        await disableConstraints.ExecuteNonQueryAsync(ct);

        async Task MoveTarget(int offset, int currencyId, CancellationToken token)
        {
            await using var move = new NpgsqlCommand("""
                UPDATE "CurrencyEntries" SET "PostingDate" = @date, "CurrencyId" = @currency WHERE "EntryId" = 2
                """, writer);
            move.Parameters.AddWithValue("date", _day.AddHours(offset));
            move.Parameters.AddWithValue("currency", currencyId);
            Assert.Equal(1, await move.ExecuteNonQueryAsync(token));
        }

        long[] targets = [2, 3, 300, 400];
        commands.AfterDiscovery(token => MoveTarget(hours, currency, token));
        var legacy = await OwnerRunningTotals.After(
            context.CurrencyEntries.AsNoTracking().Where(row => row.UserId == _owner).Select(row => new OwnerRunningTotals.Row
            {
                EntryId = row.EntryId,
                PartitionId = row.CurrencyId,
                PostingDate = row.PostingDate,
                ValueChange = row.ValueChange
            }), targets, ct);
        Assert.Equal(hours == 1, legacy.ContainsKey(2));
        if (hours == 1) Assert.Equal(_day.AddHours(1), legacy[2].PostingDate);

        await MoveTarget(0, 0, ct);
        commands.AfterDiscovery(token => MoveTarget(hours, currency, token));
        var actual = await new CashTransactionRepository(context).GetBalancesAfter(_owner, targets, ct);

        Assert.Equal(overflow ? 1 : 0, commands.OverflowCount);
        Assert.Equal(legacy.OrderBy(pair => pair.Key), actual.OrderBy(pair => pair.Key));

        var refreshed = await new CashTransactionRepository(context).GetBalancesAfter(_owner, targets, ct);
        Assert.True(refreshed.ContainsKey(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostgreSql_CancelBlockedStatement_AndReadAgainOnSameContext(bool pauseOverflow)
    {
        var testCancellation = TestContext.Current.CancellationToken;
        var commands = new HistoryCommands();
        await using var database = await RunningTotalsDatabase.Create("PostgreSql", commands);
        await SeedConcurrentCash(database.Context, pauseOverflow, testCancellation);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await using var writer = await OpenWriter(database.Context, ct);
        await using var transaction = await writer.BeginTransactionAsync(ct);
        await using var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1)", writer, transaction);
        await lockCommand.ExecuteNonQueryAsync(ct);
        commands.PauseOnOverflow = pauseOverflow;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var repository = new CashTransactionRepository(database.Context);
        var pending = repository.GetBalancesAfter(_owner, [2, 300], cancellation.Token);
        await WaitForBlockedStatement(commands, writer, ct);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10), testCancellation));
        await transaction.RollbackAsync(ct);

        var recovered = await repository.GetBalancesAfter(_owner, [2, 300], ct);
        Assert.Equal(9.03m, recovered[2].Total);
        Assert.Equal(pauseOverflow ? 269.07m : 15.07m, recovered[300].Total);
    }

    private static async Task SeedConcurrentCash(AppDbContext context, bool overflow, CancellationToken ct)
    {
        context.CurrencyEntries.AddRange(
            Cash(1, _owner, 0, _day.AddDays(-1), 7.01m),
            Cash(2, _owner, 0, _day, 2.02m),
            Cash(3, _owner, 0, _day, 3.03m),
            Cash(300, _owner, 0, _day.AddDays(1), 3.01m));
        if (overflow)
            context.CurrencyEntries.AddRange(Enumerable.Range(4, 254).Select(i => Cash(i, _owner, 0, _day, 1m)));
        await context.SaveChangesAsync(ct);
    }

    private static async Task<NpgsqlConnection> OpenWriter(AppDbContext context, CancellationToken ct)
    {
        var writer = new NpgsqlConnection(context.Database.GetConnectionString());
        await writer.OpenAsync(ct);
        return writer;
    }

    private static async Task WaitForBlockedStatement(HistoryCommands commands, NpgsqlConnection writer, CancellationToken ct)
    {
        var readerPid = await commands.WaitingProcess.Task.WaitAsync(ct);
        await using var waiting = new NpgsqlCommand("SELECT pg_backend_pid() = ANY(pg_blocking_pids(@reader))", writer);
        waiting.Parameters.AddWithValue("reader", readerPid);
        while (await waiting.ExecuteScalarAsync(ct) is false)
            await Task.Delay(20, ct);
    }

    private sealed class HistoryCommands : DbCommandInterceptor
    {
        private Func<CancellationToken, Task>? _mutation;
        private int _readsUntilMutation;

        public int SpanCount { get; private set; }
        public int OverflowCount { get; private set; }
        public bool? PauseOnOverflow { get; set; }
        public TaskCompletionSource<int> WaitingProcess { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void AfterDiscovery(Func<CancellationToken, Task> mutation)
        {
            _mutation = mutation;
            _readsUntilMutation = 2;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (_mutation is not null && --_readsUntilMutation == 0)
            {
                var mutation = _mutation;
                _mutation = null;
                await mutation(cancellationToken);
            }
            var span = command.CommandText.Contains("/* bounded history span */", StringComparison.Ordinal);
            var overflow = command.CommandText.Contains("/* history-probe window */", StringComparison.Ordinal);
            if (span) SpanCount++;
            if (overflow) OverflowCount++;
            if ((PauseOnOverflow == false && span) || (PauseOnOverflow == true && overflow))
            {
                PauseOnOverflow = null;
                command.CommandText = $"""
                    WITH paused AS MATERIALIZED (SELECT pg_advisory_xact_lock(1))
                    SELECT result.* FROM paused CROSS JOIN ({command.CommandText}) AS result
                    """;
                WaitingProcess.SetResult(((NpgsqlConnection)command.Connection!).ProcessID);
            }
            return result;
        }
    }

    private static CashEntry Cash(long id, int owner, int currencyId, DateTime date, decimal change) =>
        new(id, date, change) { UserId = owner, CurrencyId = currencyId };

    private static BondEntry Bond(long id, int owner, int definitionId, DateTime date, decimal change) =>
        new(id, date, change, definitionId) { UserId = owner };

    private static BondDetails Definition(int id) =>
        new($"Bond {id}", "Issuer", DateOnly.FromDateTime(_day), DateOnly.FromDateTime(_day.AddYears(1)), []) { Id = id };

    // Stable explicit IDs make the same tie-break assertions usable on every provider.
    private sealed class RunningTotalsContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<CashEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondDetails>().Property(e => e.Id).ValueGeneratedNever();
        }
    }

    // Relational cases own disposable databases. Foreign keys are disabled only in this fixture so the identity graph stays out of the query contract.
    private sealed class RunningTotalsDatabase(AppDbContext context, bool deleteDatabase) : IAsyncDisposable
    {
        public AppDbContext Context { get; } = context;

        public static async Task<RunningTotalsDatabase> Create(string provider, DbCommandInterceptor? interceptor = null)
        {
            var ct = TestContext.Current.CancellationToken;
            var options = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "InMemory") options.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else if (provider == "Sqlite") options.UseSqlite("Data Source=:memory:;Foreign Keys=False");
            else
            {
                var connection = Environment.GetEnvironmentVariable($"FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION");
                if (provider == "PostgreSql" && string.IsNullOrWhiteSpace(connection))
                {
                    Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), "Docker is required to exercise PostgreSQL.");
                    options.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct));
                }
                else
                {
                    Assert.SkipUnless(!string.IsNullOrWhiteSpace(connection), $"Set FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION for disposable {provider} tests.");
                    var builder = new DbConnectionStringBuilder { ConnectionString = connection, ["Database"] = $"fm_totals_{Guid.NewGuid():N}" };
                    if (provider == "PostgreSql") options.UseNpgsql(builder.ConnectionString);
                    else options.UseSqlServer(builder.ConnectionString);
                }
            }
            if (interceptor is not null) options.AddInterceptors(interceptor);
            var context = new RunningTotalsContext(options.Options);
            if (provider == "Sqlite") await context.Database.OpenConnectionAsync(ct);
            await context.Database.EnsureCreatedAsync(ct);
            if (provider == "PostgreSql")
            {
                await context.Database.OpenConnectionAsync(ct);
                await context.Database.ExecuteSqlRawAsync("SET session_replication_role = replica", ct);
            }
            if (provider == "SqlServer")
                await context.Database.ExecuteSqlRawAsync("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL'", ct);
            return new RunningTotalsDatabase(context, provider is "PostgreSql" or "SqlServer");
        }

        public async ValueTask DisposeAsync()
        {
            if (deleteDatabase) await Context.Database.EnsureDeletedAsync(CancellationToken.None);
            await Context.DisposeAsync();
        }
    }
}
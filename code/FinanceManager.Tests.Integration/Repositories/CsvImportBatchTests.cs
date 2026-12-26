using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Shared.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Data.Common;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// What a CSV import leaves in the database when it saves rows together: every valid row once and in order, also when the database
/// refuses one of them or the import is cancelled. The same scenarios run on every provider, on PostgreSQL and SQL Server in one
/// disposable container each.
/// </summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class CsvImportBatchTests : IDisposable
{
    private const int _currency = 0;

    // More than the 140 and 512 characters the columns hold.
    private static readonly string _tooLong = new('x', 600);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private DbContextOptions<AppDbContext> _options = new();
    private int _owner;
    private long _listing;

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    public async Task Imports_WorkLocally(string provider)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        if (provider == "InMemory")
        {
            builder.UseInMemoryDatabase(Guid.NewGuid().ToString());
        }
        else
        {
            _connection.Open();
            builder.UseSqlite(_connection);
        }

        await Use(builder);
        // SQLite ignores column lengths and the in-memory provider refuses nothing, so only SQLite gets a rule that refuses rows.
        if (provider == "Sqlite")
        {
            await using var context = new AppDbContext(_options);
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER "LongContractor" BEFORE INSERT ON "CurrencyEntries" WHEN length(NEW."ContractorDetails") > 140 BEGIN SELECT RAISE(ABORT, 'too long'); END;
                CREATE TRIGGER "LongNotes" BEFORE INSERT ON "InvestmentTransactions" WHEN length(NEW."Description") > 512 BEGIN SELECT RAISE(ABORT, 'too long'); END;
                """, TestContext.Current.CancellationToken);
        }

        await RunScenarios(refusesRows: provider == "Sqlite");
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Imports_WorkOnADatabaseServer(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), $"Docker is required for the {provider} import test.");
        var containerName = $"fm-csv-import-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql")
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api")).UseOpenIddict();
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, ct));
            await Use(builder);

            await RunScenarios(refusesRows: true);
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    public void Dispose() => _connection.Dispose();

    private async Task RunScenarios(bool refusesRows)
    {
        await CashRowsAreSavedOnceAndInOrder();
        await ACancelledCashImportKeepsExactlyTheReportedRows();
        await TradesAreSavedOnceAndInOrder();
        if (!refusesRows) return;

        await ACashSaveThatFailsAfterItsCommitIsReportedAsUnconfirmed_AndImportingAgainAddsNothingTwice();
        await ATradeSaveThatFailsAfterItsCommitIsReportedAsUnconfirmed_AndImportingAgainAddsNothingTwice();
        await ASingleTradeWhoseCommitFailsIsReportedAsUnconfirmed();
        await ARefusedCashRowFailsAlone();
        await ARefusedTradeFailsAlone();
        await ATradeThatFailedOnItsOwnIsNotSavedLater();
    }

    private async Task CashRowsAreSavedOnceAndInOrder()
    {
        var result = await ImportCash([.. Enumerable.Range(1, 1_200).Select(Row)]);

        Assert.Equal((1_200, 0), (result.Imported, result.Failed));
        Assert.Equal(Enumerable.Range(1, 1_200).Reverse().Select(x => (decimal)x), await SavedCash());
    }

    private async Task ARefusedCashRowFailsAlone()
    {
        var result = await ImportCash([.. Enumerable.Range(1, 700).Select(day => day is 300 or 301 ? Row(day) with { ContractorDetails = _tooLong } : Row(day))]);

        Assert.Equal((698, 2), (result.Imported, result.Failed));
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(Enumerable.Range(1, 700).Where(x => x is not (300 or 301)).Reverse().Select(x => (decimal)x), await SavedCash());
    }

    private async Task ACancelledCashImportKeepsExactlyTheReportedRows()
    {
        using var cancellation = new CancellationTokenSource();
        var reported = 0;

        await Assert.ThrowsAsync<OperationCanceledException>(() => ImportCash([.. Enumerable.Range(1, 1_200).Select(Row)], cancellation.Token,
            (_, imported, _) =>
            {
                reported = imported;
                cancellation.Cancel();
                return Task.CompletedTask;
            }));

        Assert.Equal(500, reported);
        Assert.Equal(reported, (await SavedCash()).Count);
    }

    private async Task TradesAreSavedOnceAndInOrder()
    {
        var errors = await AddTrades([.. Enumerable.Range(1, 600).Select(x => Trade(x))]);

        Assert.All(errors, Assert.Null);
        Assert.Equal(Enumerable.Range(1, 600).Select(x => (decimal)x), await SavedTrades());
    }

    private async Task ARefusedTradeFailsAlone()
    {
        var errors = await AddTrades([.. Enumerable.Range(1, 60).Select(x => Trade(x, x == 30 ? _tooLong : null))]);

        Assert.Equal([29], errors.Index().Where(x => x.Item is not null).Select(x => x.Index));
        Assert.Equal(Enumerable.Range(1, 60).Where(x => x != 30).Select(x => (decimal)x), await SavedTrades());
    }

    private async Task ATradeThatFailedOnItsOwnIsNotSavedLater()
    {
        await using var context = new AppDbContext(_options);
        await Clear(context);
        var service = TradeService(context);

        await Assert.ThrowsAsync<InvestmentTransactionCommandException>(() =>
            service.AddOwnerAsync(Trade(1, _tooLong), _owner, TestContext.Current.CancellationToken));
        var errors = await service.AddOwnerBatchAsync([Trade(2), Trade(3)], _owner, TestContext.Current.CancellationToken);

        Assert.All(errors, Assert.Null);
        Assert.Equal([2m, 3m], await SavedTrades());
    }

    private async Task ACashSaveThatFailsAfterItsCommitIsReportedAsUnconfirmed_AndImportingAgainAddsNothingTwice()
    {
        IReadOnlyList<CurrencyEntryImport> rows = [.. Enumerable.Range(1, 600).Select(Row)];
        await using (var context = new AppDbContext(_options))
            await Clear(context);

        var first = await ImportCash(rows, options: FailingAfterTheFirstCommit());
        var again = await ImportCash(rows, options: _options);

        Assert.Equal((100, 500), (first.Imported, first.Failed));
        Assert.StartsWith("500 entries with dates from", Assert.Single(first.Errors));
        Assert.Equal((0, 0, 600), (again.Imported, again.Failed, again.Conflicts.Count(x => x.Reason == "Exact match")));
        Assert.Equal(600, (await SavedCash()).Count);
    }

    private async Task ATradeSaveThatFailsAfterItsCommitIsReportedAsUnconfirmed_AndImportingAgainAddsNothingTwice()
    {
        IReadOnlyList<InvestmentTradeImportRow> rows = [.. Enumerable.Range(2, 600).Select(row =>
            new InvestmentTradeImportRow(row, new DateOnly(2026, 1, 1), $"listing:{_listing}", InvestmentTransactionTypeDto.Buy, row, 10m, "USD"))];
        await using (var context = new AppDbContext(_options))
            await Clear(context);
        var cache = new Mock<ICacheInvalidator>();

        var first = await ImportTrades(rows, FailingAfterTheFirstCommit(), cache.Object);
        var again = await ImportTrades(rows, _options, Mock.Of<ICacheInvalidator>());

        Assert.Equal((100, 500, true), (first.Imported, first.Failed, first.SaveUnconfirmed));
        Assert.StartsWith("500 trades between CSV rows 2 and 501 may have been saved", Assert.Single(first.Errors));
        // Once for each of the two batches.
        cache.Verify(x => x.InvalidateUser(_owner, It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Equal((0, 0, 600), (again.Imported, again.Failed, again.ExactMatches));
        Assert.Equal(600, (await SavedTrades()).Count);
    }

    private async Task ASingleTradeWhoseCommitFailsIsReportedAsUnconfirmed()
    {
        await using (var context = new AppDbContext(_options))
            await Clear(context);
        var cache = new Mock<ICacheInvalidator>();
        await using var failing = new AppDbContext(FailingAfterTheFirstCommit());

        var error = await Assert.ThrowsAsync<InvestmentTransactionCommandException>(() =>
            TradeService(failing, cache.Object).AddOwnerAsync(Trade(1), _owner, TestContext.Current.CancellationToken));

        Assert.Equal(InvestmentTransactionCommandException.SaveUnconfirmedCode, error.Code);
        cache.Verify(x => x.InvalidateUser(_owner, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal([1m], await SavedTrades());
    }

    private DbContextOptions<AppDbContext> FailingAfterTheFirstCommit() =>
        new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(new LostCommitAnswerInterceptor()).Options;

    // With options the rows already saved stay, otherwise the import starts with no rows.
    private async Task<Domain.Transactions.Import.ImportResult> ImportCash(IReadOnlyList<CurrencyEntryImport> rows, CancellationToken? cancellationToken = null,
        Func<int, int, int, Task>? onProgress = null, DbContextOptions<AppDbContext>? options = null)
    {
        await using var context = new AppDbContext(options ?? _options);
        if (options is null) await Clear(context);
        var plan = Mock.Of<IUserPlanVerifier>(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>()) == Task.FromResult(true));
        return await new CashImportService(new CashEntryRepository(context), new ImportEntryLimitValidator(plan), new EfAtomicOperation(context),
            NullLogger<CashImportService>.Instance).ImportOwnerEntries(_owner, _currency, rows, cancellationToken ?? TestContext.Current.CancellationToken, onProgress: onProgress);
    }

    private async Task<IReadOnlyList<Exception?>> AddTrades(IReadOnlyList<CreateInvestmentTradeRequest> trades)
    {
        await using var context = new AppDbContext(_options);
        await Clear(context);
        return await TradeService(context).AddOwnerBatchAsync(trades, _owner, TestContext.Current.CancellationToken);
    }

    private async Task<InvestmentTradeImportService.Result> ImportTrades(
        IReadOnlyList<InvestmentTradeImportRow> rows, DbContextOptions<AppDbContext> options, ICacheInvalidator cache)
    {
        await using var context = new AppDbContext(options);
        var plan = Mock.Of<IUserPlanVerifier>(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>()) == Task.FromResult(true));
        return await new InvestmentTradeImportService(Mock.Of<IInvestmentInstrumentSearchService>(), Mock.Of<IInstrumentImportService>(),
            new AssetListingRepository(context), new InvestmentTransactionRepository(context), TradeService(context, cache),
            new ImportEntryLimitValidator(plan), NullLogger<InvestmentTradeImportService>.Instance)
            .ImportAsync(_owner, rows, TestContext.Current.CancellationToken);
    }

    private static InvestmentTransactionService TradeService(AppDbContext context, ICacheInvalidator? cache = null) => new(
        new AssetListingRepository(context), new InvestmentTransactionRepository(context), Mock.Of<IInvestmentInstrumentSearchService>(),
        Mock.Of<IInstrumentImportService>(), new EfAtomicOperation(context), cache ?? Mock.Of<ICacheInvalidator>(), Mock.Of<ICurrencyRepository>(),
        NullLogger<InvestmentTransactionService>.Instance);

    // In the order the ids were given out, which decides the order of rows with the same date.
    private async Task<List<decimal>> SavedCash()
    {
        await using var context = new AppDbContext(_options);
        return await context.CurrencyEntries.OrderBy(x => x.EntryId).Select(x => x.ValueChange).ToListAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<decimal>> SavedTrades()
    {
        await using var context = new AppDbContext(_options);
        return await context.InvestmentTransactions.OrderBy(x => x.EntryId).Select(x => x.Quantity).ToListAsync(TestContext.Current.CancellationToken);
    }

    private static CurrencyEntryImport Row(int day) => new(new DateTime(2020, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddDays(day), day, "Shop", "Payment");

    private CreateInvestmentTradeRequest Trade(int quantity, string? notes = null) =>
        new(_listing, InvestmentTransactionTypeDto.Buy, quantity, 10m, "USD", new DateOnly(2026, 1, 1), null, notes);

    private static async Task Clear(AppDbContext context)
    {
        context.RemoveRange(context.CurrencyEntries);
        context.RemoveRange(context.InvestmentTransactions);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();
    }

    /// <summary>Stores the first transaction and then fails, as when the connection is lost before the answer to a commit arrives.</summary>
    private sealed class LostCommitAnswerInterceptor : DbTransactionInterceptor
    {
        private bool _failed;

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (_failed) return Task.CompletedTask;
            _failed = true;
            throw new TimeoutException("The answer to the commit was lost.");
        }
    }

    private async Task Use(DbContextOptionsBuilder<AppDbContext> builder)
    {
        _options = builder.Options;
        await using var context = new AppDbContext(_options);
        // PostgreSQL gets the column types of the real migrations.
        if (context.Database.IsNpgsql()) await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        else await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var user = new UserDto { Login = "imports", Password = "x", CreationDate = DateTime.UtcNow };
        var listing = new AssetListing { Asset = new Asset { Name = "Synthetic Fund" }, Ticker = "SYN", ExchangeMic = "XTST", ExchangeName = "Test", TradingCurrency = "USD" };
        context.AddRange(user, listing);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        (_owner, _listing) = (user.Id, listing.Id);
    }
}
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>The database keeps a bond and its transactions together, also when both change at the same moment.</summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class BondForeignKeyTests
{
    private const string _previous = "AddRecurringSubscriptionCurrency";
    private const string _migration = "AddBondEntryBondForeignKey";
    private const int _owner = 7;
    private const int _missingBond = 999;
    private DbContextOptions<AppDbContext> _options = null!;
    private string _connectionString = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public Task FirstPurchaseDuringDeletion_NeverLosesItsBond(string provider) => WithDatabase(provider, async isPostgres =>
    {
        await using (AppDbContext setup = new(_options))
        {
            await setup.Database.EnsureCreatedAsync(Ct);
            setup.Users.Add(new() { Login = "owner", Password = "x", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
            await setup.SaveChangesAsync(Ct);
        }

        RaceInterceptor race = new();
        using FinanceManagerApiTestApp app = new(
            services => services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(race)),
            hostSettings: new Dictionary<string, string?>
            {
                ["UseInMemoryDatabase"] = "false",
                ["DatabaseProvider"] = isPostgres ? "PostgreSQL" : "SqlServer",
                ["ConnectionStrings:FinanceManagerDb"] = _connectionString,
            });
        await using (AppDbContext reading = new(_options))
        {
            JwtTokenGenerator tokens = new(new OptionsWrapper<JwtAuthOptions>(new OptionsProvider().Get<JwtAuthOptions>("JwtConfig")));
            var token = tokens.GenerateToken("owner", (await reading.Users.SingleAsync(Ct)).Id, UserRole.Admin);
            app.Client.DefaultRequestHeaders.Authorization = new("Bearer", token!.AccessToken);
        }

        // The deletion comes first: the purchase has found the bond, but has not saved yet.
        var bond = await AddBond();
        HttpResponseMessage? deletion = null;
        race.BeforePurchaseIsSaved = async () => deletion = await Delete(bond);
        var purchase = await Purchase(bond);
        await AssertPurchaseRefused(bond, deletion!, purchase);

        // The purchase comes first: it is saved just before the deletion looks for transactions.
        bond = await AddBond();
        race.BeforeDeletionStarts = async () => purchase = await Purchase(bond);
        deletion = await Delete(bond);
        await AssertDeletionRefused(bond, deletion, purchase);

        // The purchase is saved after the deletion has looked for transactions and before it removes the bond.
        bond = await AddBond();
        Task<HttpResponseMessage>? saving = null;
        race.BeforeBondIsRemoved = async () =>
        {
            TaskCompletionSource inserting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            race.BeforePurchaseIsSaved = () =>
            {
                inserting.SetResult();
                return Task.CompletedTask;
            };
            saving = Task.Run(() => Purchase(bond), Ct);
            await inserting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            // PostgreSQL lets the purchase finish. SQL Server makes it wait for the deletion.
            if (isPostgres) await saving;
            else Assert.NotSame(saving, await Task.WhenAny(saving, Task.Delay(500, Ct)));
        };
        deletion = await Delete(bond);
        if (isPostgres) await AssertDeletionRefused(bond, deletion, await saving!);
        else await AssertPurchaseRefused(bond, deletion, await saving!);

        Task<HttpResponseMessage> Delete(BondDetails target) =>
            app.Client.DeleteAsync($"api/BondDetails/{target.Id}?version={Uri.EscapeDataString(target.Version)}", Ct);

        Task<HttpResponseMessage> Purchase(BondDetails target) =>
            app.Client.PostAsJsonAsync("api/transactions/bonds", new SaveBondEntryRequest(target.Id, new(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc), 3m, null), Ct);
    });

    private async Task AssertPurchaseRefused(BondDetails bond, HttpResponseMessage deletion, HttpResponseMessage purchase)
    {
        Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, purchase.StatusCode);
        Assert.Contains(UnknownBondException.Reason, await purchase.Content.ReadAsStringAsync(Ct));
        await using AppDbContext reading = new(_options);
        Assert.False(await reading.Bonds.AnyAsync(b => b.Id == bond.Id, Ct));
        Assert.False(await reading.BondEntries.AnyAsync(e => e.BondDetailsId == bond.Id, Ct));
    }

    private async Task AssertDeletionRefused(BondDetails bond, HttpResponseMessage deletion, HttpResponseMessage purchase)
    {
        Assert.Equal(HttpStatusCode.OK, purchase.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deletion.StatusCode);
        Assert.Contains("This bond has transactions, so it can't be deleted.", await deletion.Content.ReadAsStringAsync(Ct));
        await using AppDbContext reading = new(_options);
        Assert.True(await reading.Bonds.AnyAsync(b => b.Id == bond.Id, Ct));
        Assert.Equal(1, await reading.BondEntries.CountAsync(e => e.BondDetailsId == bond.Id, Ct));
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public Task Migration_KeepsTransactionsWithoutBond_AndProtectsTheOthers(string provider) => WithDatabase(provider, async isPostgres =>
    {
        await using AppDbContext context = new(_options);
        var migrator = context.GetService<IMigrator>();
        // The migration history starts with PostgreSQL-only DDL, so SQL Server gets the current model and only this migration's own steps.
        if (isPostgres) await migrator.MigrateAsync(_previous, Ct);
        else
        {
            await context.Database.EnsureCreatedAsync(Ct);
            await Run(new Api.Migrations.AddBondEntryBondForeignKey { ActiveProvider = context.Database.ProviderName! }.DownOperations);
        }
        var bond = await AddBond();
        Assert.True(await Purchase(bond.Id));
        await Apply();
        Assert.True(await CoversAllRows());

        await Revert();
        Assert.True(await Purchase(_missingBond));
        await Apply();
        Assert.False(await CoversAllRows());

        // The old transaction is untouched and can still be edited and deleted.
        BondEntryRepository entries = new(context);
        var orphan = await context.BondEntries.AsNoTracking().SingleAsync(e => e.BondDetailsId == _missingBond, Ct);
        Assert.Equal(3m, orphan.ValueChange);
        orphan.Description = "edited";
        Assert.True(await entries.UpdateByOwner(_owner, orphan, Ct));

        // New and changed transactions need a bond. A refused one does not stop the next.
        await Assert.ThrowsAsync<UnknownBondException>(() => entries.Add(Entry(_missingBond), Ct));
        Assert.True(await entries.Add(Entry(bond.Id), Ct));
        var valid = await context.BondEntries.AsNoTracking().FirstAsync(e => e.BondDetailsId == bond.Id, Ct);
        valid.BondDetailsId = _missingBond;
        await Assert.ThrowsAsync<UnknownBondException>(() => entries.UpdateByOwner(_owner, valid, Ct));
        var refused = await Assert.ThrowsAsync<BondChangeRefusedException>(() => new BondDetailsRepository(context).DeleteAsync(bond.Id, Ct));
        Assert.Equal("This bond has transactions, so it can't be deleted.", refused.Message);
        Assert.True(await entries.DeleteByOwner(_owner, orphan.EntryId, Ct));

        Task Apply() => isPostgres
            ? migrator.MigrateAsync(_migration, Ct)
            : Run(new Api.Migrations.AddBondEntryBondForeignKey { ActiveProvider = context.Database.ProviderName! }.UpOperations);

        Task Revert() => isPostgres
            ? migrator.MigrateAsync(_previous, Ct)
            : Run(new Api.Migrations.AddBondEntryBondForeignKey { ActiveProvider = context.Database.ProviderName! }.DownOperations);

        async Task Run(IReadOnlyList<MigrationOperation> operations)
        {
            foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(operations))
                await context.Database.ExecuteSqlRawAsync(command.CommandText, Ct);
        }

        Task<bool> CoversAllRows() => context.Database.SqlQueryRaw<bool>(isPostgres
            ? """SELECT convalidated AS "Value" FROM pg_constraint WHERE conname = 'FK_BondEntries_Bonds_BondDetailsId'"""
            : "SELECT CAST(1 - is_not_trusted AS bit) AS [Value] FROM sys.foreign_keys WHERE name = 'FK_BondEntries_Bonds_BondDetailsId'").SingleAsync(Ct);
    });

    private async Task WithDatabase(string provider, Func<bool, Task> test)
    {
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(Ct), $"Docker is required for the {provider} bond test.");
        var containerName = $"fm-bond-key-{Guid.NewGuid():N}";
        try
        {
            var isPostgres = provider == "PostgreSql";
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            _connectionString = isPostgres
                ? await DisposableDatabaseServer.StartPostgres(containerName, Ct)
                : await DisposableDatabaseServer.StartSqlServer(containerName, Ct);
            if (isPostgres) builder.UseNpgsql(_connectionString, b => b.MigrationsAssembly("FinanceManager.Api"));
            else builder.UseSqlServer(_connectionString, b => b.MigrationsAssembly("FinanceManager.Api"));
            _options = builder.Options;
            await test(isPostgres);
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    private async Task<BondDetails> AddBond()
    {
        await using AppDbContext context = new(_options);
        var currency = await context.Currencies.FirstOrDefaultAsync(Ct);
        if (currency is null) context.Currencies.Add(currency = new() { Id = 2, ShortName = "EUR", Symbol = "€" });
        BondDetails bond = new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31), [new() { DateValue = "2026-12-31", Rate = 0.01m }], currency);
        await new BondDetailsRepository(context).AddAsync(bond, Ct);
        return bond;
    }

    private async Task<bool> Purchase(int bondId)
    {
        await using AppDbContext context = new(_options);
        return await new BondEntryRepository(context).Add(Entry(bondId), Ct);
    }

    private static BondEntry Entry(int bondId) => new(0, new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc), 3m, bondId) { UserId = _owner };

    /// <summary>Runs the other request at a chosen moment of the first one. Each action runs once.</summary>
    private sealed class RaceInterceptor : SaveChangesInterceptor, IDbTransactionInterceptor
    {
        private Func<Task>? _beforeDeletionStarts;
        private Func<Task>? _beforePurchaseIsSaved;
        private Func<Task>? _beforeBondIsRemoved;

        public Func<Task> BeforeDeletionStarts { set => _beforeDeletionStarts = value; }
        public Func<Task> BeforePurchaseIsSaved { set => _beforePurchaseIsSaved = value; }
        public Func<Task> BeforeBondIsRemoved { set => _beforeBondIsRemoved = value; }

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (eventData.IsolationLevel == IsolationLevel.Serializable) await RunOnce(ref _beforeDeletionStarts);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var changes = eventData.Context!.ChangeTracker;
            if (changes.Entries<BondEntry>().Any(e => e.State == EntityState.Added)) await RunOnce(ref _beforePurchaseIsSaved);
            if (changes.Entries<BondDetails>().Any(e => e.State == EntityState.Deleted)) await RunOnce(ref _beforeBondIsRemoved);
            return result;
        }

        private static Task RunOnce(ref Func<Task>? action) => Interlocked.Exchange(ref action, null)?.Invoke() ?? Task.CompletedTask;
    }
}
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.TransactionRules.Entities;
using FinanceManager.Domain.TransactionRules.Services;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Alerts.Repositories;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Features.Labels.Repositories;
using FinanceManager.Infrastructure.Features.TransactionRules.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// Applying the rules to the existing history saves one page of entries at a time. The rows must end up exactly as they did
/// when every changed entry was saved on its own, which <see cref="ApplyOneByOne"/> still does.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ApplyTransactionRulesBatchTests
{
    private const int _owner = 1;
    private const int _other = 2;
    private const int _pageSize = 200;
    private static readonly DateTime _jan1 = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static TheoryData<string, int> Histories => new()
    {
        { nameof(MixedRules), 0 },
        { nameof(MixedRules), 1 },
        { nameof(MixedRules), _pageSize - 1 },
        { nameof(MixedRules), _pageSize },
        { nameof(MixedRules), _pageSize + 1 },
        { nameof(MixedRules), 3 * _pageSize + 7 },
        { nameof(StopAfterTheFirstMatch), _pageSize + 1 },
        { nameof(RulesThatChangeNothing), _pageSize + 1 },
    };

    [Theory]
    [MemberData(nameof(Histories))]
    public async Task ApplyToHistory_LeavesTheSameRows_AsSavingEveryEntryOnItsOwn(string rules, int entries)
    {
        var ct = TestContext.Current.CancellationToken;
        var definitions = rules switch
        {
            nameof(MixedRules) => MixedRules(),
            nameof(StopAfterTheFirstMatch) => StopAfterTheFirstMatch(),
            _ => RulesThatChangeNothing()
        };
        using var oneByOne = new Database(entries, definitions);
        using var batched = new Database(entries, definitions);
        var untouched = await batched.Rows(ct);

        var expected = await ApplyOneByOne(oneByOne.Context, ct);
        var actual = await Service(batched.Context).ApplyRetroactivelyAsync(_owner, new ApplyTransactionRules(true), ct);

        Assert.Equal(expected, (actual.Examined, actual.Updated));
        Assert.Equal(entries, actual.Examined);
        Assert.Equal(await oneByOne.Rows(ct), await batched.Rows(ct));
        // Guards the comparison itself: these rules must change something, the others must not.
        if (rules == nameof(RulesThatChangeNothing) || entries == 0)
            Assert.Equal(untouched, await batched.Rows(ct));
        else
            Assert.NotEqual(untouched, await batched.Rows(ct));

        // Applying again, now to rows the rules already changed, must agree as well.
        expected = await ApplyOneByOne(oneByOne.Context, ct);
        actual = await Service(batched.Context).ApplyRetroactivelyAsync(_owner, new ApplyTransactionRules(true), ct);
        Assert.Equal(expected, (actual.Examined, actual.Updated));
        Assert.Equal(await oneByOne.Rows(ct), await batched.Rows(ct));
    }

    [Fact]
    public async Task ApplyToHistory_LeavesTheSameAlertStates_AsSavingEveryEntryOnItsOwn()
    {
        var ct = TestContext.Current.CancellationToken;
        const int entries = _pageSize + 1;
        using var oneByOne = new Database(entries, MixedRules());
        using var batched = new Database(entries, MixedRules());
        foreach (var context in new[] { oneByOne.Context, batched.Context })
        {
            // The merchant name exists only after the rules ran, so its alert can trigger only on the saved rows.
            context.FinancialAlerts.AddRange(
                new FinancialAlert(_owner, "merchant", AlertType.MerchantSpending, AlertComparisonOperator.GreaterThan, 1m, currencyId: 0, merchantName: "Shop One"),
                new FinancialAlert(_owner, "label", AlertType.CategorySpending, AlertComparisonOperator.GreaterThan, 1m, currencyId: 0, labelName: "Food"),
                new FinancialAlert(_owner, "never", AlertType.LargeTransaction, AlertComparisonOperator.GreaterThan, 1_000_000m, currencyId: 0));
            await context.SaveChangesAsync(ct);
            context.ChangeTracker.Clear();
        }

        await ApplyOneByOne(oneByOne.Context, ct);
        await Alerts(oneByOne.Context, entries).EvaluateAlertsAsync(_owner, ct);
        await Service(batched.Context, Alerts(batched.Context, entries)).ApplyRetroactivelyAsync(_owner, new ApplyTransactionRules(true), ct);

        var actual = await AlertStates(batched.Context, ct);
        Assert.Equal(await AlertStates(oneByOne.Context, ct), actual);
        Assert.Equal([AlertTriggerStatus.Triggered, AlertTriggerStatus.Triggered, AlertTriggerStatus.Healthy], actual.Select(state => state.Status));
    }

    [Fact]
    public async Task ApplyToHistory_WhenAPageFailsToSave_ChangesNoneOfItsEntries_AndKeepsEarlierPages()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new Database(3 * _pageSize,
            [Rule("""[{"type":"Description","pattern":"payment"}]""", """[{"type":"NormalizeDescription","value":"tidy"},{"type":"SetLabels","labels":["Rent"],"replaceExisting":true}]""")]);
        var before = await database.Rows(ct);
        var newestFirst = await database.Context.CurrencyEntries.AsNoTracking().Where(e => e.UserId == _owner)
            .OrderByDescending(e => e.PostingDate).ThenByDescending(e => e.EntryId).Select(e => e.EntryId).ToListAsync(ct);
        // The database refuses one entry in the middle of the second page: of 600 entries, newest first, 299 is the 301st.
        await database.Context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER refuse BEFORE UPDATE ON CurrencyEntries WHEN OLD.Description = 'payment 299' BEGIN SELECT RAISE(ABORT, 'refused'); END", ct);

        await Assert.ThrowsAsync<DbUpdateException>(() => Service(database.Context).ApplyRetroactivelyAsync(_owner, new ApplyTransactionRules(true), ct));
        database.Context.ChangeTracker.Clear();

        var firstPage = newestFirst.Take(_pageSize).ToHashSet();
        var saved = await database.Context.CurrencyEntries.AsNoTracking().Include(e => e.Labels).Where(e => firstPage.Contains(e.EntryId)).ToListAsync(ct);
        Assert.Equal(_pageSize, saved.Count);
        Assert.All(saved, entry => Assert.Equal(("tidy", "Rent"), (entry.Description, Assert.Single(entry.Labels).Name)));
        bool OutsideFirstPage(string row) => !firstPage.Contains(long.Parse(row.Split('|')[0]));
        Assert.Equal(before.Where(OutsideFirstPage), (await database.Rows(ct)).Where(OutsideFirstPage));
    }

    [Theory]
    [InlineData("""{"type":"NormalizeDescription","value":"tidy"}""")]
    [InlineData("""{"type":"SetLabels","labels":["Salary"],"replaceExisting":true}""")]
    public async Task ApplyToHistory_WhenAnEntryIsDeletedDuringTheSave_SkipsIt_AndUpdatesTheRest(string action)
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new Database(5, [Rule("""[{"type":"Description","pattern":"payment"}]""", $"[{action}]")]);
        var deleted = await database.Context.CurrencyEntries.Where(e => e.Description == "payment 2").Select(e => e.EntryId).SingleAsync(ct);
        var saves = 0;
        database.Context.SavingChanges += (_, _) =>
        {
            // After the batch was read, before it is written.
            if (saves++ == 0) database.Context.CurrencyEntries.Where(e => e.EntryId == deleted).ExecuteDelete();
        };

        var result = await Service(database.Context).ApplyRetroactivelyAsync(_owner, new ApplyTransactionRules(true), ct);

        Assert.Equal((5, 4), (result.Examined, result.Updated));
        Assert.Equal(2, saves);
        var left = await database.Context.CurrencyEntries.AsNoTracking().Include(e => e.Labels).Where(e => e.UserId == _owner).ToListAsync(ct);
        Assert.Equal(4, left.Count);
        Assert.All(left, entry => Assert.True(entry.Description == "tidy" || entry.Labels.Any(label => label.Name == "Salary") && entry.Labels.Count == 1));
    }

    [Fact]
    public async Task UpdateByOwner_ReplacesFieldsAndLabels_AndSkipsForeignAndMissingEntries()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new Database(3, []);
        var stored = await database.Context.CurrencyEntries.AsNoTracking().Include(e => e.Labels).OrderBy(e => e.EntryId).ToListAsync(ct);
        var mine = stored.Where(e => e.UserId == _owner).ToList();
        var foreign = stored.First(e => e.UserId == _other);
        var food = await database.Context.FinancialLabels.AsNoTracking().SingleAsync(l => l.Name == "Food", ct);
        var missingLabel = new FinancialLabel { Id = 999, Name = "Missing" };

        var updated = await new CashEntryRepository(database.Context).UpdateByOwner(_owner,
        [
            new CashEntry(mine[0].EntryId, _jan1.AddDays(9), 1) { Description = "first", Labels = [food, missingLabel] },
            new CashEntry(mine[1].EntryId, _jan1, 2) { Description = "second", ContractorDetails = "shop", UserId = _other, CurrencyId = 7 },
            new CashEntry(foreign.EntryId, _jan1, 3) { Description = "foreign" },
            new CashEntry(999_999, _jan1, 4) { Description = "missing" }
        ], ct);

        Assert.Equal(2, updated);
        Assert.Empty(database.Context.ChangeTracker.Entries());
        var after = await database.Context.CurrencyEntries.AsNoTracking().Include(e => e.Labels).ToDictionaryAsync(e => e.EntryId, ct);
        Assert.Equal((_jan1.AddDays(9), 1m, "first", null), Fields(after[mine[0].EntryId]));
        Assert.Equal("Food", Assert.Single(after[mine[0].EntryId].Labels).Name);
        Assert.Equal((_jan1, 2m, "second", "shop"), Fields(after[mine[1].EntryId]));
        Assert.Empty(after[mine[1].EntryId].Labels);
        Assert.Equal((_owner, mine[1].CurrencyId), (after[mine[1].EntryId].UserId, after[mine[1].EntryId].CurrencyId));
        Assert.Equal(Fields(mine[2]), Fields(after[mine[2].EntryId]));
        Assert.Equal(Fields(foreign), Fields(after[foreign.EntryId]));
    }

    [Fact]
    public async Task UpdateByOwner_SavesNothing_WhenOneEntryIsInvalid()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new Database(2, []);
        var before = await database.Rows(ct);
        var ids = await database.Context.CurrencyEntries.Where(e => e.UserId == _owner).Select(e => e.EntryId).ToListAsync(ct);

        await Assert.ThrowsAsync<DbUpdateException>(() => new CashEntryRepository(database.Context).UpdateByOwner(_owner,
            [new CashEntry(ids[0], _jan1, 1) { Description = "valid" }, new CashEntry(ids[1], _jan1, 2) { Description = null! }], ct));

        Assert.Equal(before, await database.Rows(ct));
    }

    [Fact]
    public async Task UpdateByOwner_RejectsAZeroOwner_AndAcceptsAnEmptyBatch()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new Database(0, []);
        var repository = new CashEntryRepository(database.Context);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.UpdateByOwner(0, [new CashEntry(1, _jan1, 1)], ct));
        Assert.Equal(0, await repository.UpdateByOwner(_owner, [], ct));
    }

    // Before the batched save: page through the history and save each changed entry with its own write.
    private static async Task<(int Examined, int Updated)> ApplyOneByOne(AppDbContext context, CancellationToken ct)
    {
        var application = await Service(context).LoadApplicationAsync(_owner, ct);
        var entries = new CashEntryRepository(context);
        var history = new CashTransactionRepository(context);
        var (examined, updated) = (0, 0);
        OwnerHistoryBoundary? boundary = null;
        while (true)
        {
            var page = await history.GetHistory(_owner, new OwnerHistoryQuery(null, null, _pageSize, boundary, IncludeDetails: false), ct);
            foreach (var entry in await entries.GetByIds(_owner, [.. page.Select(row => row.EntryId)], ct))
            {
                examined++;
                if (application.ApplyTo(entry) && await entries.UpdateByOwner(_owner, entry, ct)) updated++;
            }

            if (page.Count < _pageSize) return (examined, updated);
            boundary = new OwnerHistoryBoundary(page[^1].PostingDate, page[^1].EntryId, IncludeEqualId: false);
        }
    }

    private static TransactionRuleService Service(AppDbContext context, IFinancialAlertService? alerts = null) => new(new TransactionRuleRepository(context), new TransactionRuleEngineService(),
        new FinancialLabelsRepository(context), new CashTransactionRepository(context), new CashEntryRepository(context),
        alerts ?? Mock.Of<IFinancialAlertService>(), NullLogger<TransactionRuleService>.Instance);

    // Evaluated on the day of the newest entry, so the alerts' current month always holds entries.
    private static FinancialAlertService Alerts(AppDbContext context, int entries) => new(new FinancialAlertRepository(context),
        new CashTransactionRepository(context), new CurrencyRepository(context), Mock.Of<IRecurringTransactionDetectorService>(),
        new FinancialAlertEvaluator([new MerchantSpendingConditionEvaluator(), new CategorySpendingConditionEvaluator(), new LargeTransactionConditionEvaluator()]),
        Mock.Of<IDateTimeProvider>(time => time.UtcNow == _jan1.AddDays(entries / 3).AddHours(12)), NullLogger<FinancialAlertService>.Instance);

    private static async Task<List<(AlertTriggerStatus Status, decimal? Value, string? Fingerprint, DateTime? At)>> AlertStates(AppDbContext context, CancellationToken ct) =>
        [.. (await context.FinancialAlerts.AsNoTracking().ToListAsync(ct)).OrderBy(alert => alert.AlertType == AlertType.LargeTransaction).ThenBy(alert => alert.Title)
            .Select(alert => (alert.LastStatus, alert.LastTriggeredValue, alert.LastTriggeredConditionFingerprint, alert.LastTriggeredAt))];

    private static (DateTime, decimal, string, string?) Fields(CashEntry entry) =>
        (entry.PostingDate, entry.ValueChange, entry.Description, entry.ContractorDetails);

    // Rules that build on each other, add and replace labels, clear a contractor, and name a label that does not exist.
    private static List<TransactionRuleDefinition> MixedRules() =>
    [
        Rule("""[{"type":"Contractor","pattern":"shop 1"}]""", """[{"type":"NormalizeContractor","value":"Shop One"},{"type":"SetLabels","labels":["Food"]}]"""),
        Rule("""[{"type":"Contractor","pattern":"Shop One"}]""", """[{"type":"NormalizeDescription","value":"Groceries"},{"type":"SetLabels","labels":["Missing"]}]"""),
        Rule("""[{"type":"Contractor","pattern":"shop 2"}]""", """[{"type":"SetLabels","labels":["Rent","food"],"replaceExisting":true}]"""),
        Rule("""[{"type":"Direction","direction":0}]""", """[{"type":"SetLabels","labels":["Salary"]}]"""),
        Rule("""[{"type":"Contractor","pattern":"shop 3"}]""", """[{"type":"SetLabels","labels":[],"replaceExisting":true}]"""),
    ];

    private static List<TransactionRuleDefinition> StopAfterTheFirstMatch() =>
    [
        Rule("""[{"type":"Contractor","pattern":"shop 1"}]""", """[{"type":"SetLabels","labels":["Food"]}]""", stop: true),
        Rule("""[{"type":"Description","pattern":"payment"}]""", """[{"type":"SetLabels","labels":["Rent"]}]"""),
    ];

    private static List<TransactionRuleDefinition> RulesThatChangeNothing() =>
    [
        Rule("""[{"type":"Contractor","pattern":"nobody"}]""", """[{"type":"NormalizeDescription","value":"never"}]"""),
        Rule("""[{"type":"Contractor","pattern":"shop"}]""", """[{"type":"SetLabels","labels":["Missing"]}]"""),
    ];

    private static TransactionRuleDefinition Rule(string conditions, string actions, bool stop = false) =>
        new() { UserId = _owner, Name = "rule", ConditionsJson = conditions, ActionsJson = actions, StopProcessing = stop };

    // The same deterministic history every time: shared timestamps, both directions, labels that differ only by case, and rows of another owner.
    private sealed class Database : IDisposable
    {
        private readonly SqliteConnection _connection = new("DataSource=:memory:");

        public Database(int entries, List<TransactionRuleDefinition> rules)
        {
            _connection.Open();
            Context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
            Context.Database.EnsureCreated();
            foreach (var id in new[] { _owner, _other })
                Context.Users.Add(new() { Id = id, Login = $"user{id}", Password = "unused", CreationDate = _jan1 });

            FinancialLabel[] labels = [new() { Name = "Food" }, new() { Name = "FOOD" }, new() { Name = "Rent" }, new() { Name = "Salary" }];
            Context.FinancialLabels.AddRange(labels);
            // Ordered saves, so both databases hand out the same ids.
            Context.SaveChanges();

            for (var index = 0; index < entries + 3; index++)
            {
                var entry = new CashEntry(0, _jan1.AddDays(index / 3), index % 4 == 0 ? 10 + index : -10 - index)
                {
                    UserId = index < entries ? _owner : _other,
                    Description = $"payment {index}",
                    ContractorDetails = index % 7 == 6 ? null : $"SHOP {index % 5}"
                };
                if (index % 3 == 1) entry.Labels.Add(labels[index % 4]);
                if (index % 6 == 4) entry.Labels.Add(labels[(index + 1) % 4]);
                Context.CurrencyEntries.Add(entry);
            }

            Context.SaveChanges();
            for (var index = 0; index < rules.Count; index++)
            {
                rules[index].Order = index + 1;
                Context.TransactionRules.Add(rules[index]);
            }

            Context.SaveChanges();
            Context.ChangeTracker.Clear();
        }

        public AppDbContext Context { get; }

        public async Task<List<string>> Rows(CancellationToken ct) =>
            [.. (await Context.CurrencyEntries.AsNoTracking().Include(e => e.Labels).OrderBy(e => e.EntryId).ToListAsync(ct)).Select(e =>
                $"{e.EntryId}|{e.UserId}|{e.CurrencyId}|{e.PostingDate:O}|{e.ValueChange}|{e.Description}|{e.ContractorDetails ?? "<null>"}|{string.Join(',', e.Labels.Select(l => l.Id).Order())}")];

        public void Dispose()
        {
            Context.Dispose();
            _connection.Dispose();
        }
    }
}
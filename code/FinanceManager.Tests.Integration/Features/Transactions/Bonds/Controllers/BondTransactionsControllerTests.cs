using FinanceManager.Application.Identity.Users;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Transactions.Bonds.Controllers;

[Trait("Category", "Integration")]
public class BondTransactionsControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _route = "api/transactions/bonds";
    private const int _owner = 1;
    private const int _other = 2;
    private const int _guest = -7;
    private const int _bondA = 11;
    private const int _bondB = 12;
    private const int _missingBond = 99;
    private static readonly DateTime _day = new(2024, 6, 3, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<IUserPlanVerifier> _planVerifier = new();
    private TestDatabase? _database;

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _database = new TestDatabase();
        var descriptor = services.SingleOrDefault(x => x.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor is not null) services.Remove(descriptor);
        services.AddSingleton(_database.Context);

        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        services.AddSingleton(_planVerifier.Object);
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        _database = null;
        GC.SuppressFinalize(this);
    }

    private AppDbContext Db => _database!.Context;

    // Bond 11 is in the default currency (PLN); every other definition shares one USD instance.
    private static BondDetails Bond(int id, Currency? currency = null) => new($"Bond {id}", "Issuer", new DateOnly(2023, 1, 1), new DateOnly(2030, 1, 1),
        [new BondCalculationMethod { Id = id, DateOperator = DateOperator.UntilDate, DateValue = "2030-01-01", Rate = 0.05m }], currency)
    { Id = id };

    private void Seed()
    {
        Db.Bonds.AddRange(Bond(_bondA), Bond(_bondB, new Currency(1, "USD", "$")));
        Db.SaveChanges();
    }

    private async Task<long> SeedEntry(int userId, int bondId, DateTime date, decimal valueChange, string description = "seed")
    {
        var entry = new BondEntry(0, date, valueChange, bondId) { UserId = userId, Description = description };
        Db.BondEntries.Add(entry);
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return entry.EntryId;
    }

    private async Task<int> SeedLabel(string name)
    {
        var label = new FinancialLabel { Name = name };
        Db.FinancialLabels.Add(label);
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return label.Id;
    }

    private static SaveBondEntryRequest Save(int bond = _bondA, decimal valueChange = 100m, IReadOnlyList<int>? labels = null, string? description = "Purchase") =>
        new(bond, _day.AddHours(9), valueChange, description, labels);

    [Fact]
    public async Task Anonymous_IsUnauthorizedOnEveryRoute()
    {
        ClearAuthorization();
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] rows = [new(_day, 1m, _bondA)];
        var responses = new[]
        {
            await Client.PostAsJsonAsync(_route, Save(), ct),
            await Client.PutAsJsonAsync(_route + "/1", Save(), ct),
            await Client.DeleteAsync(_route + "/1", ct),
            await Client.PostAsJsonAsync(_route + "/import", rows, ct),
            await Client.PostAsJsonAsync(_route + "/import/resolve", new BondImportResolveRequestDto(rows, []), ct),
            await Client.GetAsync(_route + "/matured-holdings", ct),
            await Client.GetAsync(_route + "/redemption-candidates", ct),
            await Client.PostAsJsonAsync(_route + "/1/confirm-full-redemption",
                new ConfirmBondRedemptionRequest(_bondA, _day, 0.67m, 0.01m, true), ct),
            await Client.GetAsync(_route + "/export?bondDetailsId=11&startDate=2024-01-01&endDate=2024-12-31", ct),
            await Client.GetAsync(_route + "/export/range?bondDetailsId=11", ct),
        };
        Assert.All(responses, x => Assert.Equal(HttpStatusCode.Unauthorized, x.StatusCode));
    }

    [Fact]
    public async Task MaturedHoldings_OnlyOffersTheOwnersRemainingUnits_UntilRedemptionIsSaved()
    {
        var ct = TestContext.Current.CancellationToken;
        var maturity = new DateOnly(2024, 9, 30);
        var held = Bond(_bondA);
        held.EndEmissionDate = new DateOnly(2023, 5, 1);
        held.CalculationMethods =
        [
            new() { Id = 1, DateValue = "2024-09-30", Rate = 0.05m },
            new() { Id = 2, DateValue = "2024-06-30", Rate = 0.04m },
        ];
        var accruing = Bond(_bondB, new Currency(1, "USD", "$"));
        accruing.EndEmissionDate = held.EndEmissionDate;
        accruing.CalculationMethods = [new() { Id = 3, DateValue = "9999-12-31", Rate = 0.06m }];
        Db.Bonds.AddRange(held, accruing);
        await SeedEntry(_owner, _bondA, _day, 3m);
        await SeedEntry(_owner, _bondA, _day.AddDays(1), -0.75m);
        await SeedEntry(_other, _bondA, _day, 9m);
        await SeedEntry(_owner, _bondB, _day, 1m);
        Authorize("owner", _owner, UserRole.User);

        var holdings = await Client.GetFromJsonAsync<List<MaturedBondHoldingDto>>(_route + "/matured-holdings", ct);

        var holding = Assert.Single(Assert.IsType<List<MaturedBondHoldingDto>>(holdings));
        Assert.Equal(new MaturedBondHoldingDto(_bondA, held.Name, 2.25m, maturity), holding);
        Assert.Equal(4, await Db.BondEntries.CountAsync(ct));
        using var response = await Client.PostAsJsonAsync(_route,
            new SaveBondEntryRequest(holding.BondDetailsId, holding.MaturityDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), -holding.Units, null), ct);
        response.EnsureSuccessStatusCode();
        Assert.Empty((await Client.GetFromJsonAsync<List<MaturedBondHoldingDto>>(_route + "/matured-holdings", ct))!);
    }

    [Theory]
    [InlineData(34, 1, 68)]
    [InlineData(33, -1, 66)]
    public async Task RedemptionReview_RequiresConfirmationAndOnlyCorrectsTheOwnersFinalSale(
        int hundredthsPurchased, int residual, int corrected)
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var units = hundredthsPurchased / 100m;
        await SeedEntry(_owner, _bondA, _day, units);
        await SeedEntry(_owner, _bondA, _day, units);
        var sale = await SeedEntry(_owner, _bondA, _day, -0.67m, "Original sale");
        var entry = await Db.BondEntries.SingleAsync(e => e.EntryId == sale, ct);
        entry.Labels.Add(new FinancialLabel { Name = "Keep this label" });
        await Db.SaveChangesAsync(ct);
        await SeedEntry(_other, _bondA, _day, 1m);
        var otherSale = await SeedEntry(_other, _bondA, _day, -0.99m);
        await SeedEntry(_owner, _bondB, _day, 2m);
        await SeedEntry(_owner, _bondB, _day, -1m);
        var report = _route + "/redemption-candidates";
        var confirm = $"{_route}/{sale}/confirm-full-redemption";

        var proposal = Assert.Single((await Client.GetFromJsonAsync<List<BondRedemptionCandidateDto>>(report, ct))!);
        Assert.Equal(new BondRedemptionCandidateDto(_bondA, "Bond 11", sale, _day, 0.67m,
            residual / 100m, corrected / 100m), proposal);
        var request = new ConfirmBondRedemptionRequest(_bondA, _day, 0.67m, proposal.ResidualUnits, false);
        using var unconfirmed = await Client.PostAsJsonAsync(confirm, request, ct);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        request = request with { ConfirmFullRedemption = true };
        using var mismatch = await Client.PostAsJsonAsync(confirm, request with { SaleUnits = 1m }, ct);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        using var crossOwner = await Client.PostAsJsonAsync($"{_route}/{otherSale}/confirm-full-redemption",
            new ConfirmBondRedemptionRequest(_bondA, _day, 0.99m, 0.01m, true), ct);
        Assert.Equal(HttpStatusCode.Conflict, crossOwner.StatusCode);
        Assert.Equal(-0.67m, (await Db.BondEntries.AsNoTracking().SingleAsync(e => e.EntryId == sale, ct)).ValueChange);

        using var saved = await Client.PostAsJsonAsync(confirm, request, ct);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        using var duplicate = await Client.PostAsJsonAsync(confirm, request, ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Empty((await Client.GetFromJsonAsync<List<BondRedemptionCandidateDto>>(report, ct))!);
        var rows = await Db.BondEntries.AsNoTracking().Include(e => e.Labels).OrderBy(e => e.EntryId).ToListAsync(ct);
        Assert.Equal([units, units, -corrected / 100m, 1m, -0.99m, 2m, -1m], rows.Select(e => e.ValueChange));
        Assert.Equal(sale, rows[2].EntryId);
        Assert.Equal(_day, rows[2].PostingDate);
        Assert.Equal("Original sale", rows[2].Description);
        Assert.Equal("Keep this label", Assert.Single(rows[2].Labels).Name);
    }

    [Fact]
    public async Task RedemptionReview_DoesNotCorrectAfterAnEarlierPurchaseChangesOrAnotherEntryAppears()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var purchase = await SeedEntry(_owner, _bondA, _day.AddDays(-1), 0.68m);
        var sale = await SeedEntry(_owner, _bondA, _day, -0.67m);
        var confirm = $"{_route}/{sale}/confirm-full-redemption";
        var request = new ConfirmBondRedemptionRequest(_bondA, _day, 0.67m, 0.01m, true);
        var first = await Db.BondEntries.SingleAsync(e => e.EntryId == purchase, ct);
        first.ValueChange = 0.66m;
        await Db.SaveChangesAsync(ct);

        using var changed = await Client.PostAsJsonAsync(confirm, request, ct);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        first.ValueChange = 0.68m;
        await SeedEntry(_owner, _bondA, _day.AddDays(1), 1m);
        using var reopened = await Client.PostAsJsonAsync(confirm, request, ct);
        Assert.Equal(HttpStatusCode.Conflict, reopened.StatusCode);
        Assert.Equal(-0.67m, (await Db.BondEntries.AsNoTracking().SingleAsync(e => e.EntryId == sale, ct)).ValueChange);
    }

    [Fact]
    public async Task Create_StoresAnOwnerRowWithASignedDelta_AndReturnsThePersistedRow()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var label = await SeedLabel("bonds");

        using var response = await Client.PostAsJsonAsync(_route, Save(_bondA, -40m, [label]), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<BondTransactionLogItemDto>(ct);
        Assert.NotNull(dto);
        Assert.Equal(-40m, dto.ValueChange);
        Assert.Equal(_bondA, dto.BondDetailsId);
        Assert.Equal("Bond 11", dto.BondName);
        Assert.Equal("PLN", dto.Currency);
        Assert.Equal("Purchase", dto.Description);
        Assert.Equal("bonds", Assert.Single(dto.Labels).Name);
        var stored = await Db.BondEntries.SingleAsync(ct);
        Assert.Equal(dto.EntryId, stored.EntryId);
        Assert.Equal(_owner, stored.UserId);
    }

    [Fact]
    public async Task Create_RejectsInvalidInput()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var unknownBond = await Client.PostAsJsonAsync(_route, Save(_missingBond), ct);
        using var unknownLabel = await Client.PostAsJsonAsync(_route, Save(labels: [4242]), ct);
        using var ancientDate = await Client.PostAsJsonAsync(_route, Save() with { PostingDate = new DateTime(1800, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, ct);
        using var longDescription = await Client.PostAsJsonAsync(_route, Save(description: new string('x', 513)), ct);

        Assert.All(new[] { unknownBond, unknownLabel, ancientDate, longDescription }, x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
        Assert.Empty(Db.BondEntries);
    }

    [Fact]
    public async Task ManualEntry_RejectsUnitsWithMoreThanTwoDecimals()
    {
        Seed();
        var id = await SeedEntry(_owner, _bondA, _day, 5m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var create = await Client.PostAsJsonAsync(_route, Save(valueChange: 0.334m), ct);
        using var update = await Client.PutAsJsonAsync($"{_route}/{id}", Save(valueChange: -0.334m), ct);

        foreach (var response in new[] { create, update })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("at most 2 decimal places", await response.Content.ReadAsStringAsync(ct));
        }
        Assert.Equal(5m, (await Db.BondEntries.AsNoTracking().SingleAsync(ct)).ValueChange);
    }

    [Theory]
    [InlineData("/import")]
    [InlineData("/import/resolve")]
    public async Task Import_RejectsTheWholeFileWhenARowHasMoreThanTwoDecimals(string path)
    {
        Seed();
        var id = await SeedEntry(_owner, _bondA, _day, 5m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] rows = [new(_day.AddHours(1), 1m, _bondA), new(_day.AddHours(2), 0.334m, _bondA)];

        using var response = path == "/import"
            ? await Client.PostAsJsonAsync(_route + path, rows, ct)
            : await Client.PostAsJsonAsync(_route + path, new BondImportResolveRequestDto(rows, []), ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains("at most 2 decimal places", message);
        Assert.Contains("2024-06-03 has 0.334", message);
        Assert.Equal(id, (await Db.BondEntries.AsNoTracking().SingleAsync(ct)).EntryId);
    }

    [Fact]
    public async Task Create_IsRefusedWhenThePlanLimitIsReached()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(false);

        using var response = await Client.PostAsJsonAsync(_route, Save(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(Db.BondEntries);
    }

    [Fact]
    public async Task GuestWithNegativeId_OwnsItsEntries()
    {
        Seed();
        Authorize("guest", _guest, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var created = await Client.PostAsJsonAsync(_route, Save(), ct);
        var dto = await created.Content.ReadFromJsonAsync<BondTransactionLogItemDto>(ct);
        using var updated = await Client.PutAsJsonAsync($"{_route}/{dto!.EntryId}", Save(valueChange: 5m), ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(_guest, (await Db.BondEntries.SingleAsync(ct)).UserId);

        using var deleted = await Client.DeleteAsync($"{_route}/{dto.EntryId}", ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(Db.BondEntries);
    }

    [Fact]
    public async Task AnotherOwnersOrMissingEntry_IsTheSameNotFound()
    {
        Seed();
        var foreign = await SeedEntry(_other, _bondA, _day, 5m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        var responses = new[]
        {
            await Client.PutAsJsonAsync($"{_route}/{foreign}", Save(), ct),
            await Client.PutAsJsonAsync($"{_route}/987654", Save(), ct),
            await Client.DeleteAsync($"{_route}/{foreign}", ct),
            await Client.DeleteAsync($"{_route}/987654", ct),
        };

        Assert.All(responses, x => Assert.Equal(HttpStatusCode.NotFound, x.StatusCode));
        Assert.Equal(5m, (await Db.BondEntries.SingleAsync(ct)).ValueChange);
    }

    [Fact]
    public async Task Update_CanMoveToAnotherDefinition_AndHandlesLabels()
    {
        Seed();
        var first = await SeedLabel("first");
        var second = await SeedLabel("second");
        var id = await SeedEntry(_owner, _bondA, _day, 5m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var moved = await Client.PutAsJsonAsync($"{_route}/{id}", Save(_bondB, 30m, [first], "Moved"), ct);
        var dto = await moved.Content.ReadFromJsonAsync<BondTransactionLogItemDto>(ct);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(_bondB, dto!.BondDetailsId);
        Assert.Equal("Bond 12", dto.BondName);
        Assert.Equal(["first"], dto.Labels.Select(x => x.Name));

        // Omitted label ids keep the labels, an explicit list replaces them, an empty list clears them.
        using var kept = await Client.PutAsJsonAsync($"{_route}/{id}", Save(_bondB, 31m), ct);
        Assert.Equal(["first"], (await kept.Content.ReadFromJsonAsync<BondTransactionLogItemDto>(ct))!.Labels.Select(x => x.Name));
        using var swapped = await Client.PutAsJsonAsync($"{_route}/{id}", Save(_bondB, 32m, [second]), ct);
        Assert.Equal(["second"], (await swapped.Content.ReadFromJsonAsync<BondTransactionLogItemDto>(ct))!.Labels.Select(x => x.Name));
        using var cleared = await Client.PutAsJsonAsync($"{_route}/{id}", Save(_bondB, 33m, []), ct);
        Assert.Empty((await cleared.Content.ReadFromJsonAsync<BondTransactionLogItemDto>(ct))!.Labels);
        using var unknownBond = await Client.PutAsJsonAsync($"{_route}/{id}", Save(_missingBond), ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknownBond.StatusCode);

        Db.ChangeTracker.Clear();
        var stored = await Db.BondEntries.SingleAsync(ct);
        Assert.Equal(33m, stored.ValueChange);
        Assert.Equal(_bondB, stored.BondDetailsId);
        Assert.Equal(_owner, stored.UserId);
    }

    [Fact]
    public async Task Update_KeepsAnUnchangedDefinitionWhoseCatalogRecordIsGone()
    {
        Seed();
        var id = await SeedEntry(_owner, _missingBond, _day, 5m);
        Authorize("owner", _owner, UserRole.User);

        using var response = await Client.PutAsJsonAsync($"{_route}/{id}", Save(_missingBond, 6m), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(6m, (await Db.BondEntries.SingleAsync(TestContext.Current.CancellationToken)).ValueChange);
    }

    [Fact]
    public async Task Export_ListsOnlyTheOwnersRowsOfTheDefinitionInRange()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(1), 10m, description: "first");
        await SeedEntry(_owner, _bondA, _day.AddHours(2), -3m, description: "free");
        await SeedEntry(_owner, _bondB, _day.AddHours(3), 99m, description: "other definition");
        await SeedEntry(_other, _bondA, _day.AddHours(4), 98m, description: "other owner");
        await SeedEntry(_owner, _bondA, _day.AddDays(40), 97m, description: "out of range");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.GetAsync($"{_route}/export?bondDetailsId={_bondA}&startDate=2024-06-03T00:00:00Z&endDate=2024-06-03T23:59:59Z", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("bond-11-20240603-20240603.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var lines = (await response.Content.ReadAsStringAsync(ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("Id,PostingDate,ValueChange,Bond,Description", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.EndsWith(",2024-06-03T01:00:00Z,10,Bond 11,first", lines[1][lines[1].IndexOf(',')..]);
        Assert.EndsWith(",2024-06-03T02:00:00Z,-3,Bond 11,free", lines[2][lines[2].IndexOf(',')..]);
    }

    [Fact]
    public async Task Export_RejectsAMissingUnknownOrReversedRequest()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var responses = new[]
        {
            await Client.GetAsync($"{_route}/export?startDate=2024-01-01&endDate=2024-12-31", ct),
            await Client.GetAsync($"{_route}/export?bondDetailsId={_missingBond}&startDate=2024-01-01&endDate=2024-12-31", ct),
            await Client.GetAsync($"{_route}/export?bondDetailsId={_bondA}&startDate=2024-12-31&endDate=2024-01-01", ct),
        };

        Assert.All(responses, x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
    }

    [Fact]
    public async Task ExportRange_SpansOnlyTheOwnersRowsOfTheDefinition()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddDays(2).AddHours(7), 10m);
        await SeedEntry(_owner, _bondA, _day.AddHours(1), -3m);
        await SeedEntry(_owner, _bondB, _day.AddDays(-30), 99m);
        await SeedEntry(_other, _bondA, _day.AddDays(-60), 98m);
        await SeedEntry(_other, _bondA, _day.AddDays(60), 97m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.GetAsync($"{_route}/export/range?bondDetailsId={_bondA}", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var range = await response.Content.ReadFromJsonAsync<TransactionEntryDateRangeDto>(ct);
        Assert.NotNull(range);
        Assert.Equal(_day.AddHours(1), range.FirstPostingDate);
        Assert.Equal(_day.AddDays(2).AddHours(7), range.LastPostingDate);
    }

    [Fact]
    public async Task ExportRange_IsNoContentWhenOnlySomeoneElseHasEntries()
    {
        Seed();
        await SeedEntry(_other, _bondB, _day, 1m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.GetAsync($"{_route}/export/range?bondDetailsId={_bondB}", ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task ExportRange_RejectsAMissingOrUnknownDefinition()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var responses = new[]
        {
            await Client.GetAsync($"{_route}/export/range", ct),
            await Client.GetAsync($"{_route}/export/range?bondDetailsId={_missingBond}", ct),
        };

        Assert.All(responses, x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
    }

    [Fact]
    public async Task Import_AcceptsSeveralDefinitions_ComparesAgainstEveryOwnerRow_AndOffersOnlyTheSurplus()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(8), 10m, description: "statement row");
        await SeedEntry(_owner, _bondB, _day.AddHours(9), 7m, description: "unrelated, never offered");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] rows =
        [
            new(_day.AddHours(8), 10m, _bondA, "already present"),
            new(_day.AddHours(8), 10m, _bondA, "second occurrence"),
            new(_day.AddHours(9), 8m, _bondB, "clean for bond B on a day with only unrelated rows"),
            new(_day.AddDays(1).AddHours(8), 2m, _bondB, "a clean day"),
        ];

        using var response = await Client.PostAsJsonAsync($"{_route}/import", rows, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<BondImportResult>(ct);
        Assert.Equal(2, result!.Imported);
        Assert.Equal(0, result.Failed);
        var surplus = Assert.Single(result.Conflicts, c => !c.IsExactMatch);
        Assert.Equal("second occurrence", surplus.ImportEntry!.Description);
        Assert.Null(surplus.ExistingEntry);
        Assert.Equal(1, surplus.ExistingMatchCount);
        Assert.Single(result.Conflicts, c => c.IsExactMatch);
        Db.ChangeTracker.Clear();
        var owned = await Db.BondEntries.AsNoTracking().Where(e => e.UserId == _owner).OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId).ToListAsync(ct);
        Assert.Equal([10m, 7m, 8m, 2m], owned.Select(e => e.ValueChange));
    }

    [Fact]
    public async Task Import_And_Resolve_RejectAnUnknownDefinitionAndAnEmptyBody()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] unknown = [new(_day, 1m, _bondA), new(_day, 1m, _missingBond)];

        var responses = new[]
        {
            await Client.PostAsJsonAsync($"{_route}/import", unknown, ct),
            await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto(unknown, []), ct),
            await Client.PostAsJsonAsync($"{_route}/import", Array.Empty<BondEntryImportRecordDto>(), ct),
            await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto([], []), ct),
        };

        Assert.All(responses, x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
        Assert.Empty(Db.BondEntries);
    }

    [Fact]
    public async Task Import_ReportsRowsMissingFromTheFile_AndKeepingImportedMakesOnlyThatDayAndBondMatchTheFile()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(8), 10m, description: "statement row");
        await SeedEntry(_owner, _bondA, _day.AddHours(12), 3m, description: "not in the file");
        await SeedEntry(_owner, _bondA, _day.AddDays(1).AddHours(8), 4m, description: "kept day");
        await SeedEntry(_owner, _bondA, _day.AddDays(1).AddHours(12), 6m, description: "kept, not in the file");
        await SeedEntry(_owner, _bondB, _day.AddHours(8), 7m, description: "other bond");
        await SeedEntry(_other, _bondA, _day.AddHours(8), 9m, description: "other owner");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] rows =
        [
            new(_day.AddHours(8), 10m, _bondA, "from file"),
            new(_day.AddHours(9), 5m, _bondA, "surplus"),
            new(_day.AddDays(1).AddHours(8), 4m, _bondA, "file row of the kept day"),
        ];

        using var import = await Client.PostAsJsonAsync($"{_route}/import", rows, ct);
        var result = await import.Content.ReadFromJsonAsync<BondImportResult>(ct);

        Assert.Equal(0, result!.Imported);
        // Conflicts come newest day first.
        Assert.Equal(["kept, not in the file", "not in the file"], result.Conflicts.Where(c => c.ImportEntry is null).Select(c => c.ExistingEntry!.Description));
        Assert.Equal(["surplus"], result.Conflicts.Where(c => !c.IsExactMatch && c.ImportEntry is not null).Select(c => c.ImportEntry!.Description));

        // The wizard keeps imported for the first day (all of its bond A rows) and existing for the second (nothing sent).
        using var resolve = await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto(rows[..2], result.ReviewedDays), ct);
        var resolved = await resolve.Content.ReadFromJsonAsync<BondImportResult>(ct);

        Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);
        Assert.Equal(1, resolved!.Imported); // only the surplus row is new
        Db.ChangeTracker.Clear();
        var bondA = await Db.BondEntries.AsNoTracking().Where(e => e.UserId == _owner && e.BondDetailsId == _bondA)
            .OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId).ToListAsync(ct);
        // The saved row that matches the file stays as it was, so its own description survives.
        Assert.Equal(["statement row", "surplus", "kept day", "kept, not in the file"], bondA.Select(e => e.Description));
        Assert.Equal(15m, bondA.Where(e => e.PostingDate.Date == _day).Sum(e => e.ValueChange)); // the day's change matches the file
        Assert.Equal(["other bond"], await Db.BondEntries.AsNoTracking().Where(e => e.BondDetailsId == _bondB).Select(e => e.Description).ToListAsync(ct));
        Assert.Equal(["other owner"], await Db.BondEntries.AsNoTracking().Where(e => e.UserId == _other).Select(e => e.Description).ToListAsync(ct));
    }

    // What the wizard gets with its review of these rows; the day of each overlaps a saved entry, so nothing is imported.
    private async Task<IReadOnlyList<BondImportReviewedDay>> Review(IReadOnlyList<BondEntryImportRecordDto> rows, CancellationToken ct)
    {
        using var import = await Client.PostAsJsonAsync($"{_route}/import", rows, ct);
        var result = (await import.Content.ReadFromJsonAsync<BondImportResult>(ct))!;
        Assert.Equal(0, result.Imported);
        return result.ReviewedDays;
    }

    [Theory]
    [InlineData("added")]
    [InlineData("changed")]
    [InlineData("deleted")]
    public async Task Resolve_AfterASavedEntryChanged_IsRefusedAsAWhole_AndReturnsTheFreshComparison(string change)
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(8), 10m, description: "in both");
        var reviewed = await SeedEntry(_owner, _bondA, _day.AddHours(12), 3m, description: "reviewed");
        await SeedEntry(_owner, _bondA, _day.AddDays(1).AddHours(8), 4m, description: "next day");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] rows =
        [
            new(_day.AddHours(8), 10m, _bondA), new(_day.AddHours(9), 5m, _bondA, "surplus"),
            new(_day.AddDays(1).AddHours(8), 4m, _bondA), new(_day.AddDays(1).AddHours(9), 6m, _bondA, "next surplus"),
        ];
        var review = await Review(rows, ct);
        using var edit = change switch
        {
            "added" => await Client.PostAsJsonAsync(_route, new SaveBondEntryRequest(_bondA, _day.AddHours(15), 1m, "added later", null), ct),
            "changed" => await Client.PutAsJsonAsync($"{_route}/{reviewed}", new SaveBondEntryRequest(_bondA, _day.AddHours(12), 2m, "edited later", null), ct),
            _ => await Client.DeleteAsync($"{_route}/{reviewed}", ct),
        };
        Assert.True(edit.IsSuccessStatusCode);
        var before = await Stored(ct);

        using var refused = await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto(rows, review), ct);
        var fresh = (await refused.Content.ReadFromJsonAsync<BondImportResult>(ct))!;

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(before, await Stored(ct));
        Assert.All(fresh.Conflicts, conflict => Assert.Equal(_day, conflict.DateTime.Date));
        Assert.Equal(before.Where(entry => entry.StartsWith("2024-06-03", StringComparison.Ordinal)).Count(), fresh.Conflicts.Count(conflict => conflict.ExistingEntry is not null));

        // Reviewed again, the same choice saves.
        IReadOnlyList<BondImportReviewedDay> again = [.. fresh.ReviewedDays, .. review.Where(day => day.Date != DateOnly.FromDateTime(_day))];
        using var saved = await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto(rows, again), ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(4, (await Stored(ct)).Count);
    }

    [Fact]
    public async Task Resolve_FromTwoTabs_RefusesTheOutdatedOne_AndTheSameChoicesAreHarmless()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(8), 10m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] firstFile = [new(_day.AddHours(8), 10m, _bondA), new(_day.AddHours(9), 5m, _bondA, "first file")];
        BondEntryImportRecordDto[] secondFile = [new(_day.AddHours(8), 10m, _bondA), new(_day.AddHours(10), 6m, _bondA, "second file")];
        var firstTab = new BondImportResolveRequestDto(firstFile, await Review(firstFile, ct));
        var sameChoices = new BondImportResolveRequestDto(firstFile, await Review(firstFile, ct));
        var otherFile = new BondImportResolveRequestDto(secondFile, await Review(secondFile, ct));

        using var first = await Client.PostAsJsonAsync($"{_route}/import/resolve", firstTab, ct);
        using var same = await Client.PostAsJsonAsync($"{_route}/import/resolve", sameChoices, ct);
        using var other = await Client.PostAsJsonAsync($"{_route}/import/resolve", otherFile, ct);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Conflict], [first.StatusCode, same.StatusCode, other.StatusCode]);
        var stored = await Stored(ct);
        Assert.Equal(2, stored.Count);
        Assert.Contains(stored, entry => entry.EndsWith("first file", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Resolve_WithoutTheReviewedDays_NeverSaves()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(8), 10m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] rows = [new(_day.AddHours(9), 5m, _bondA)];

        using var oldClient = await Client.PostAsJsonAsync($"{_route}/import/resolve", rows, ct);
        using var omitted = await Client.PostAsJsonAsync($"{_route}/import/resolve", new { rows }, ct);
        using var empty = await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto(rows, []), ct);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Conflict], [oldClient.StatusCode, omitted.StatusCode, empty.StatusCode]);
        Assert.Single(await Stored(ct));
    }

    private async Task<List<string>> Stored(CancellationToken ct)
    {
        Db.ChangeTracker.Clear();
        return [.. (await Db.BondEntries.AsNoTracking().Where(e => e.UserId == _owner).OrderBy(e => e.PostingDate).ToListAsync(ct))
            .Select(e => FormattableString.Invariant($"{e.PostingDate:yyyy-MM-dd HH:mm} {e.EntryId} {e.ValueChange:0.##} {e.Description}"))];
    }

    [Fact]
    public async Task Resolve_MakesTheDayMatchTheSubmittedRows_SoARetryNeverDuplicates()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(8), 10m, description: "present");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        BondEntryImportRecordDto[] accepted = [new(_day.AddHours(8), 10m, _bondA, "one"), new(_day.AddHours(8), 10m, _bondA, "two"), new(_day.AddHours(8), 10m, _bondA, "three")];
        var request = new BondImportResolveRequestDto(accepted, await Review(accepted, ct));

        using var first = await Client.PostAsJsonAsync($"{_route}/import/resolve", request, ct);
        var firstResult = await first.Content.ReadFromJsonAsync<BondImportResult>(ct);
        using var retry = await Client.PostAsJsonAsync($"{_route}/import/resolve", request, ct);
        var retryResult = await retry.Content.ReadFromJsonAsync<BondImportResult>(ct);

        Assert.Equal(2, firstResult!.Imported); // "present" already matches one of the rows
        Assert.Equal(0, retryResult!.Imported);
        Db.ChangeTracker.Clear();
        var stored = await Db.BondEntries.AsNoTracking().OrderBy(e => e.EntryId).ToListAsync(ct);
        Assert.Equal(["present", "two", "three"], stored.Select(e => e.Description));
        Assert.All(stored, e => Assert.Equal(_owner, e.UserId));
    }

    [Fact]
    public async Task Resolve_RechecksThePlanLimitForTheNetIncrease()
    {
        Seed();
        await SeedEntry(_owner, _bondA, _day.AddHours(8), 10m);
        Authorize("owner", _owner, UserRole.User);
        BondEntryImportRecordDto[] accepted = [new(_day.AddHours(8), 10m, _bondA), new(_day.AddHours(8), 10m, _bondA)];
        var ct = TestContext.Current.CancellationToken;

        var review = await Review(accepted, ct);
        // Only one more entry fits: matching the one existing row and adding a second adds exactly that.
        var spare = 1;
        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync((int _, int count) => count <= spare);
        using var fits = await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto(accepted, review), ct);
        Assert.Equal(HttpStatusCode.OK, fits.StatusCode);

        BondEntryImportRecordDto[] tooMany = [.. accepted, new(_day.AddHours(8), 10m, _bondA), new(_day.AddHours(8), 10m, _bondA)];
        spare = tooMany.Length; // the review itself also checks the plan
        review = await Review(tooMany, ct);
        spare = 1;
        using var refused = await Client.PostAsJsonAsync($"{_route}/import/resolve", new BondImportResolveRequestDto(tooMany, review), ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(2, await Db.BondEntries.CountAsync(ct));
    }
}
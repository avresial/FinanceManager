using FinanceManager.Api.Features.Labels.Services;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions;
using FinanceManager.Contracts.Transactions.Cash;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Import;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Transactions.Cash.Controllers;

[Trait("Category", "Integration")]
public class CashTransactionsControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _route = "api/transactions/cash";
    private const int _owner = 1;
    private const int _other = 2;
    private const int _guest = -7;
    private const int _pln = 0;
    private const int _usd = 1;
    private static readonly DateTime _day = new(2024, 6, 3, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<IUserPlanVerifier> _planVerifier = new();
    private readonly Mock<ILabelSetterChannel> _labelSetter = new();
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
        services.AddSingleton(_labelSetter.Object);
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        _database = null;
        GC.SuppressFinalize(this);
    }

    private AppDbContext Db => _database!.Context;

    private void Seed()
    {
        Db.Currencies.Add(new Currency(_usd, "USD", "$"));
        Db.SaveChanges();
    }

    private async Task<long> SeedEntry(int userId, int currencyId, DateTime date, decimal valueChange, string description = "seed")
    {
        var entry = new CashEntry(0, date, valueChange)
        {
            UserId = userId,
            CurrencyId = currencyId,
            Description = description,
        };
        Db.CurrencyEntries.Add(entry);
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return entry.EntryId;
    }

    private static CreateCashEntryRequest Create(int currency = _pln, decimal valueChange = -12.5m, IReadOnlyList<int>? labels = null, DateTime? date = null) =>
        new(currency, date ?? _day.AddHours(9), valueChange, "Coffee", "Cafe", labels);

    private static UpdateCashEntryRequest Update(decimal valueChange = 30m, IReadOnlyList<int>? labels = null, DateTime? date = null) =>
        new(date ?? _day.AddHours(10), valueChange, "Salary", "Employer", labels);

    private async Task<int> SeedLabel(string name)
    {
        var label = new FinancialLabel { Name = name };
        Db.FinancialLabels.Add(label);
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return label.Id;
    }

    [Fact]
    public async Task Anonymous_IsUnauthorizedOnEveryRoute()
    {
        ClearAuthorization();
        var ct = TestContext.Current.CancellationToken;
        var responses = new[]
        {
            await Client.PostAsJsonAsync(_route, Create(), ct),
            await Client.PutAsJsonAsync(_route + "/1", Update(), ct),
            await Client.DeleteAsync(_route + "/1", ct),
            await Client.PostAsJsonAsync(_route + "/import?currencyId=0", new[] { new CurrencyEntryImportRecordDto(_day, 1m) }, ct),
            await Client.GetAsync(_route + "/export?currencyId=0&startDate=2024-01-01&endDate=2024-12-31", ct),
            await Client.GetAsync(_route + "/export/range?currencyId=0", ct),
        };
        Assert.All(responses, x => Assert.Equal(HttpStatusCode.Unauthorized, x.StatusCode));
    }

    [Fact]
    public async Task Create_StoresAnOwnerRowWithASignedDelta_AndReturnsThePersistedRow()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var label = await SeedLabel("food");

        using var response = await Client.PostAsJsonAsync(_route, Create(_pln, -12.5m, [label]), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct);
        Assert.NotNull(dto);
        Assert.Equal(-12.5m, dto.ValueChange);
        Assert.Equal(_pln, dto.CurrencyId);
        Assert.Equal("PLN", dto.Currency);
        Assert.Equal("Coffee", dto.Description);
        Assert.Equal("Cafe", dto.ContractorDetails);
        Assert.Equal("food", Assert.Single(dto.Labels).Name);
        var stored = await Db.CurrencyEntries.SingleAsync(ct);
        Assert.Equal(dto.EntryId, stored.EntryId);
        Assert.Equal(_owner, stored.UserId);
        Assert.Equal(_pln, stored.CurrencyId);
        Assert.Equal(_day.AddHours(9), stored.PostingDate);
    }

    [Fact]
    public async Task Create_QueuesAnUnlabelledDescribedEntryForAiLabelingUnderItsOwner()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.PostAsJsonAsync(_route, Create(), ct);

        var dto = await response.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct);
        _labelSetter.Verify(x => x.QueueEntries(_owner,
            It.Is<IReadOnlyCollection<long>>(ids => ids.SequenceEqual(new[] { dto!.EntryId })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_DoesNotQueuePreLabelledEntriesOrGuestSandboxes()
    {
        Seed();
        var ct = TestContext.Current.CancellationToken;
        var label = await SeedLabel("food");
        Authorize("owner", _owner, UserRole.User);
        using var labelled = await Client.PostAsJsonAsync(_route, Create(labels: [label]), ct);
        Authorize("guest", _guest, UserRole.User);
        using var guest = await Client.PostAsJsonAsync(_route, Create(), ct);

        Assert.Equal(HttpStatusCode.OK, labelled.StatusCode);
        Assert.Equal(HttpStatusCode.OK, guest.StatusCode);
        _labelSetter.Verify(x => x.QueueEntries(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_InAnotherCurrency_KeepsTheCurrencyPartitionsApart()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.PostAsJsonAsync(_route, Create(_usd), ct);

        var dto = await response.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct);
        Assert.Equal("USD", dto!.Currency);
        Assert.Equal(_usd, (await Db.CurrencyEntries.SingleAsync(ct)).CurrencyId);
    }

    [Fact]
    public async Task Create_RejectsInvalidInput()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var omittedCurrency = await Client.PostAsync(_route,
            new StringContent("""{"postingDate":"2024-06-03T09:00:00Z","valueChange":1,"description":"x"}""", Encoding.UTF8, "application/json"), ct);
        using var unknownCurrency = await Client.PostAsJsonAsync(_route, Create(currency: 999), ct);
        using var unknownLabel = await Client.PostAsJsonAsync(_route, Create(labels: [12345]), ct);
        using var ancientDate = await Client.PostAsJsonAsync(_route, Create(date: new DateTime(1800, 1, 1, 0, 0, 0, DateTimeKind.Utc)), ct);
        using var missingDescription = await Client.PostAsJsonAsync(_route, Create() with { Description = "" }, ct);
        using var longContractor = await Client.PostAsJsonAsync(_route, Create() with { ContractorDetails = new string('x', 513) }, ct);

        Assert.All(new[] { omittedCurrency, unknownCurrency, unknownLabel, ancientDate, missingDescription, longContractor },
            x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
        Assert.Empty(Db.CurrencyEntries);
    }

    [Fact]
    public async Task Create_IsRefusedWhenThePlanLimitIsReached()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(false);

        using var response = await Client.PostAsJsonAsync(_route, Create(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(Db.CurrencyEntries);
    }

    [Fact]
    public async Task GuestWithNegativeId_OwnsItsEntries()
    {
        Seed();
        Authorize("guest", _guest, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var created = await Client.PostAsJsonAsync(_route, Create(), ct);
        var dto = await created.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct);
        using var updated = await Client.PutAsJsonAsync($"{_route}/{dto!.EntryId}", Update(), ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(_guest, (await Db.CurrencyEntries.SingleAsync(ct)).UserId);

        using var deleted = await Client.DeleteAsync($"{_route}/{dto.EntryId}", ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(Db.CurrencyEntries);
    }

    [Fact]
    public async Task AnotherOwnersOrMissingEntry_IsTheSameNotFound()
    {
        Seed();
        var foreign = await SeedEntry(_other, _pln, _day, 5m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        var responses = new[]
        {
            await Client.PutAsJsonAsync($"{_route}/{foreign}", Update(), ct),
            await Client.PutAsJsonAsync($"{_route}/987654", Update(), ct),
            await Client.DeleteAsync($"{_route}/{foreign}", ct),
            await Client.DeleteAsync($"{_route}/987654", ct),
        };

        Assert.All(responses, x => Assert.Equal(HttpStatusCode.NotFound, x.StatusCode));
        var untouched = await Db.CurrencyEntries.SingleAsync(ct);
        Assert.Equal(5m, untouched.ValueChange);
        Assert.Equal(_other, untouched.UserId);
    }

    [Fact]
    public async Task Update_KeepsTheCurrencyAndOwner_AndHandlesLabels()
    {
        Seed();
        var first = await SeedLabel("first");
        var second = await SeedLabel("second");
        var id = await SeedEntry(_owner, _usd, _day, 5m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var replaced = await Client.PutAsJsonAsync($"{_route}/{id}", Update(30m, [first]), ct);
        var dto = await replaced.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(30m, dto!.ValueChange);
        Assert.Equal("USD", dto.Currency);
        Assert.Equal("Salary", dto.Description);
        Assert.Equal(["first"], dto.Labels.Select(x => x.Name));

        // Omitted label ids keep the labels, an explicit list replaces them, an empty list clears them.
        using var kept = await Client.PutAsJsonAsync($"{_route}/{id}", Update(31m), ct);
        Assert.Equal(["first"], (await kept.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct))!.Labels.Select(x => x.Name));
        using var swapped = await Client.PutAsJsonAsync($"{_route}/{id}", Update(32m, [second]), ct);
        Assert.Equal(["second"], (await swapped.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct))!.Labels.Select(x => x.Name));
        using var cleared = await Client.PutAsJsonAsync($"{_route}/{id}", Update(33m, []), ct);
        Assert.Empty((await cleared.Content.ReadFromJsonAsync<CurrencyTransactionLogItemDto>(ct))!.Labels);
        using var unknown = await Client.PutAsJsonAsync($"{_route}/{id}", Update(labels: [4242]), ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        Db.ChangeTracker.Clear();
        var stored = await Db.CurrencyEntries.SingleAsync(ct);
        Assert.Equal(33m, stored.ValueChange);
        Assert.Equal(_usd, stored.CurrencyId);
        Assert.Equal(_owner, stored.UserId);
    }

    [Fact]
    public async Task Export_ListsOnlyTheOwnersRowsOfTheCurrencyInRange()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(1), 10m, description: "first");
        await SeedEntry(_owner, _pln, _day.AddHours(2), -3m, description: "free, \"quoted\"");
        await SeedEntry(_owner, _usd, _day.AddHours(3), 99m, description: "other currency");
        await SeedEntry(_other, _pln, _day.AddHours(4), 98m, description: "other owner");
        await SeedEntry(_owner, _pln, _day.AddDays(40), 97m, description: "out of range");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.GetAsync($"{_route}/export?currencyId={_pln}&startDate=2024-06-03T00:00:00Z&endDate=2024-06-03T23:59:59Z", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("cash-pln-20240603-20240603.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var lines = (await response.Content.ReadAsStringAsync(ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("Id,PostingDate,ValueChange,ContractorDetails,Description", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.EndsWith(",2024-06-03T01:00:00Z,10,,first", lines[1][lines[1].IndexOf(',')..]);
        Assert.Contains("-3", lines[2]);
        Assert.Contains("\"free, \"\"quoted\"\"\"", lines[2]);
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
            await Client.GetAsync($"{_route}/export?currencyId=999&startDate=2024-01-01&endDate=2024-12-31", ct),
            await Client.GetAsync($"{_route}/export?currencyId=0&startDate=2024-12-31&endDate=2024-01-01", ct),
        };

        Assert.All(responses, x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
    }

    [Fact]
    public async Task ExportRange_SpansOnlyTheOwnersRowsOfTheCurrency()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddDays(3).AddHours(8), 10m);
        await SeedEntry(_owner, _pln, _day.AddHours(9), -3m);
        await SeedEntry(_owner, _pln, _day.AddDays(1), 4m);
        await SeedEntry(_owner, _usd, _day.AddDays(-30), 99m);
        await SeedEntry(_other, _pln, _day.AddDays(-60), 98m);
        await SeedEntry(_other, _pln, _day.AddDays(60), 97m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.GetAsync($"{_route}/export/range?currencyId={_pln}", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var range = await response.Content.ReadFromJsonAsync<TransactionEntryDateRangeDto>(ct);
        Assert.NotNull(range);
        Assert.Equal(_day.AddHours(9), range.FirstPostingDate);
        Assert.Equal(_day.AddDays(3).AddHours(8), range.LastPostingDate);
        Assert.Equal(DateTimeKind.Utc, range.FirstPostingDate.Kind);
    }

    [Fact]
    public async Task ExportRange_IsNoContentWhenOnlySomeoneElseHasEntries()
    {
        Seed();
        await SeedEntry(_other, _usd, _day, 1m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;

        using var response = await Client.GetAsync($"{_route}/export/range?currencyId={_usd}", ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task ExportRange_RejectsAMissingOrUnknownCurrency()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var responses = new[]
        {
            await Client.GetAsync($"{_route}/export/range", ct),
            await Client.GetAsync($"{_route}/export/range?currencyId=999", ct),
        };

        Assert.All(responses, x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
    }

    [Fact]
    public async Task Import_RunsAsAnOwnerJob_AndKeepingImportedMakesTheDayMatchTheFile_LeavingOtherOwnersAndCurrenciesAlone()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m, description: "statement row");
        await SeedEntry(_owner, _pln, _day.AddHours(20), 7m, description: "not in the file");
        await SeedEntry(_owner, _usd, _day.AddHours(8), 4m, description: "other currency");
        await SeedEntry(_other, _pln, _day.AddHours(8), 3m, description: "other owner");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var (jobId, conflicts) = await StartOverlappingJob(ct);

        Assert.Equal(["surplus on the same day", null], conflicts.Select(c => c.Conflict.ImportEntry?.Description));
        Assert.Equal("not in the file", conflicts[1].Conflict.ExistingEntry!.Description);

        // Another owner never sees the job; an unknown conflict id is rejected.
        Authorize("other", _other, UserRole.User);
        using var foreign = await Client.GetAsync($"api/transactions/cash/import/jobs/{jobId}", ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Authorize("owner", _owner, UserRole.User);
        using var bogus = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve",
            new CurrencyImportResolveConflictsRequestDto { JobId = jobId, Decisions = [new("not-a-conflict", true, false)] }, ct);
        Assert.Equal(HttpStatusCode.NotFound, bogus.StatusCode);

        // Keeping imported makes the day match the file; repeating the decision is a no-op.
        var request = Decide(jobId, conflicts, pickImported: true);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var resolved = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", request, ct);
            Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        }

        Db.ChangeTracker.Clear();
        var owned = await OwnedPln(ct);
        // The saved row that matches the file stays as it was, so its own description survives.
        Assert.Equal(["statement row", "surplus on the same day", "a clean day"], owned.Select(e => e.Description));
        Assert.Equal(17m, owned.Sum(e => e.ValueChange)); // the balance change of the file
        Assert.Equal(["other currency"], await Db.CurrencyEntries.AsNoTracking().Where(e => e.CurrencyId == _usd).Select(e => e.Description).ToListAsync(ct));
        Assert.Equal(["other owner"], await Db.CurrencyEntries.AsNoTracking().Where(e => e.UserId == _other).Select(e => e.Description).ToListAsync(ct));
    }

    [Fact]
    public async Task Import_KeepingExisting_LeavesTheDayAsItWas()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m, description: "statement row");
        await SeedEntry(_owner, _pln, _day.AddHours(20), 7m, description: "not in the file");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var (jobId, conflicts) = await StartOverlappingJob(ct);

        using var resolved = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", Decide(jobId, conflicts, pickImported: false), ct);

        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        var status = await resolved.Content.ReadFromJsonAsync<CurrencyImportJobStatusDto>(ct);
        Assert.Equal(status!.ConflictCount, status.ResolvedConflictCount);
        Db.ChangeTracker.Clear();
        Assert.Equal(["statement row", "not in the file", "a clean day"], (await OwnedPln(ct)).Select(e => e.Description));
    }

    [Fact]
    public async Task Import_MixedSidesForOneDay_AreRejectedAndChangeNothing()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m, description: "statement row");
        await SeedEntry(_owner, _pln, _day.AddHours(20), 7m, description: "not in the file");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var (jobId, conflicts) = await StartOverlappingJob(ct);
        var request = new CurrencyImportResolveConflictsRequestDto
        {
            JobId = jobId,
            Decisions = [new(conflicts[0].ConflictId, true, false), new(conflicts[1].ConflictId, false, true)],
        };

        using var mixed = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", request, ct);

        Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
        Db.ChangeTracker.Clear();
        Assert.Equal(["statement row", "not in the file", "a clean day"], (await OwnedPln(ct)).Select(e => e.Description));
    }

    [Theory]
    [InlineData("added")]
    [InlineData("changed")]
    [InlineData("deleted")]
    public async Task ImportDecision_AfterASavedEntryChanged_IsRefused_KeepsEveryEntry_AndTheJobHoldsTheFreshComparison(string change)
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m, description: "statement row");
        var reviewed = await SeedEntry(_owner, _pln, _day.AddHours(20), 7m, description: "not in the file");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var (jobId, conflicts) = await StartOverlappingJob(ct);
        using var edit = change switch
        {
            "added" => await Client.PostAsJsonAsync(_route, new CreateCashEntryRequest(_pln, _day.AddHours(21), 1m, "added later", null, null), ct),
            "changed" => await Client.PutAsJsonAsync($"{_route}/{reviewed}", new UpdateCashEntryRequest(_day.AddHours(20), 8m, "edited later", null, null), ct),
            _ => await Client.DeleteAsync($"{_route}/{reviewed}", ct),
        };
        Assert.True(edit.IsSuccessStatusCode);
        Db.ChangeTracker.Clear();
        var before = (await OwnedPln(ct)).Select(e => (e.EntryId, e.ValueChange, e.Description)).ToList();

        // Sending the outdated decision again must not get through either.
        foreach (var expected in new[] { HttpStatusCode.Conflict, HttpStatusCode.NotFound })
        {
            using var refused = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", Decide(jobId, conflicts, pickImported: true), ct);
            Assert.Equal(expected, refused.StatusCode);
            Db.ChangeTracker.Clear();
            Assert.Equal(before, (await OwnedPln(ct)).Select(e => (e.EntryId, e.ValueChange, e.Description)));
        }

        var fresh = (await Client.GetFromJsonAsync<CurrencyImportJobStatusDto>($"api/transactions/cash/import/jobs/{jobId}", ct))!;
        Assert.Equal(AsyncImportJobState.CompletedWithConflicts, fresh.Status);
        Assert.Equal(0, fresh.ResolvedConflictCount);
        Assert.Equal(change switch { "added" => ["not in the file", "added later"], "changed" => ["edited later"], _ => [] },
            fresh.Conflicts.Select(c => c.Conflict.ExistingEntry?.Description).OfType<string>());

        // Reviewed again, the same choice saves.
        using var saved = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", Decide(jobId, fresh.Conflicts, pickImported: true), ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Db.ChangeTracker.Clear();
        Assert.Equal(["statement row", "surplus on the same day", "a clean day"], (await OwnedPln(ct)).Select(e => e.Description));
    }

    [Fact]
    public async Task ImportDecision_FromTwoTabs_RefusesTheOutdatedOne_AndTheSameChoicesAreHarmless()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m, description: "present");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var first = await StartTab("first file", 5m);
        var same = await StartTab("first file", 5m);
        var other = await StartTab("second file", 6m);

        using var saved = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{first.JobId}/resolve", first, ct);
        using var repeated = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{same.JobId}/resolve", same, ct);
        using var refused = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{other.JobId}/resolve", other, ct);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Conflict], [saved.StatusCode, repeated.StatusCode, refused.StatusCode]);
        Db.ChangeTracker.Clear();
        Assert.Equal(["present", "first file"], (await OwnedPln(ct)).Select(e => e.Description));

        async Task<CurrencyImportResolveConflictsRequestDto> StartTab(string description, decimal amount)
        {
            CurrencyEntryImportRecordDto[] rows = [new(_day.AddHours(8), 10m, null, "present"), new(_day.AddHours(9), amount, null, description)];
            using var start = await Client.PostAsJsonAsync($"{_route}/import?currencyId={_pln}", rows, ct);
            var jobId = (await start.Content.ReadFromJsonAsync<CurrencyImportJobStartResponseDto>(ct))!.JobId;
            return Decide(jobId, (await WaitForJob(jobId, ct)).Conflicts, pickImported: true);
        }
    }

    [Fact]
    public async Task ImportDecision_SentAgainWhileTheFirstIsRefused_DoesNotReportItAsSaved()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m, description: "present");
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var (jobId, conflicts) = await StartOverlappingJob(ct);
        TaskCompletionSource saving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> withinPlan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).Returns(() =>
        {
            saving.TrySetResult();
            return withinPlan.Task;
        });

        var first = Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", Decide(jobId, conflicts, pickImported: true), ct);
        await saving.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        var second = Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", Decide(jobId, conflicts, pickImported: true), ct);
        await Task.WhenAny(second, Task.Delay(500, ct));
        withinPlan.SetResult(false);

        using var refused = await first;
        using var alsoRefused = await second;
        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], [refused.StatusCode, alsoRefused.StatusCode]);
    }

    // The statement row is already present, a surplus row joins it on the same day, and a clean day is saved at once.
    private async Task<(Guid JobId, List<ImportJobConflict> Conflicts)> StartOverlappingJob(CancellationToken ct)
    {
        CurrencyEntryImportRecordDto[] rows =
        [
            new(_day.AddHours(8), 10m, "Shop", "already present"),
            new(_day.AddHours(8), 5m, "Shop", "surplus on the same day"),
            new(_day.AddDays(1).AddHours(8), 2m, null, "a clean day"),
        ];

        using var start = await Client.PostAsJsonAsync($"{_route}/import?currencyId={_pln}", rows, ct);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var jobId = (await start.Content.ReadFromJsonAsync<CurrencyImportJobStartResponseDto>(ct))!.JobId;
        var status = await WaitForJob(jobId, ct);

        Assert.Equal(1, status.Imported); // the clean day
        return (jobId, status.Conflicts.Where(c => !c.Conflict.IsExactMatch).ToList());
    }

    private static CurrencyImportResolveConflictsRequestDto Decide(Guid jobId, IEnumerable<ImportJobConflict> conflicts, bool pickImported) => new()
    {
        JobId = jobId,
        Decisions = [.. conflicts.Select(c => new CurrencyImportConflictResolutionDecisionDto(c.ConflictId, pickImported, !pickImported))],
    };

    private Task<List<CashEntry>> OwnedPln(CancellationToken ct) => Db.CurrencyEntries.AsNoTracking()
        .Where(e => e.UserId == _owner && e.CurrencyId == _pln).OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId).ToListAsync(ct);

    [Fact]
    public async Task ImportDecision_ThatCannotBeSavedIsReopened_SoItCanBeRetried()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        CurrencyEntryImportRecordDto[] rows = [new(_day.AddHours(8), 10m, null, "present"), new(_day.AddHours(8), 10m, null, "surplus")];
        using var start = await Client.PostAsJsonAsync($"{_route}/import?currencyId={_pln}", rows, ct);
        var jobId = (await start.Content.ReadFromJsonAsync<CurrencyImportJobStartResponseDto>(ct))!.JobId;
        var conflict = Assert.Single((await WaitForJob(jobId, ct)).Conflicts, c => !c.Conflict.IsExactMatch);
        Assert.Equal(1, conflict.Conflict.ExistingMatchCount);
        var request = new CurrencyImportResolveConflictsRequestDto { JobId = jobId, Decisions = [new(conflict.ConflictId, PickImported: true, PickExisting: false)] };

        // The plan limit is rechecked for the approved addition: refused, nothing saved, the decision stays open.
        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(false);
        using var refused = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", request, ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(1, await Db.CurrencyEntries.CountAsync(ct));
        var open = await Client.GetFromJsonAsync<CurrencyImportJobStatusDto>($"api/transactions/cash/import/jobs/{jobId}", ct);
        Assert.Equal(0, open!.ResolvedConflictCount);

        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        using var retried = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", request, ct);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Db.ChangeTracker.Clear();
        Assert.Equal(2, await Db.CurrencyEntries.CountAsync(ct));
        Assert.Equal("surplus", (await Db.CurrencyEntries.AsNoTracking().OrderByDescending(e => e.EntryId).FirstAsync(ct)).Description);
    }

    [Fact]
    public async Task ImportDecision_ThatCannotBeSaved_ReopensTheKeptDaysOfTheRequestToo()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m);
        await SeedEntry(_owner, _pln, _day.AddDays(1).AddHours(8), 10m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        CurrencyEntryImportRecordDto[] rows =
        [
            new(_day.AddHours(8), 10m, null, "present"), new(_day.AddHours(8), 10m, null, "surplus"),
            new(_day.AddDays(1).AddHours(8), 10m, null, "present next day"), new(_day.AddDays(1).AddHours(8), 10m, null, "surplus next day"),
        ];
        using var start = await Client.PostAsJsonAsync($"{_route}/import?currencyId={_pln}", rows, ct);
        var jobId = (await start.Content.ReadFromJsonAsync<CurrencyImportJobStartResponseDto>(ct))!.JobId;
        var conflicts = (await WaitForJob(jobId, ct)).Conflicts.Where(c => !c.Conflict.IsExactMatch).OrderBy(c => c.Conflict.DateTime).ToList();
        Assert.Equal(2, conflicts.Count);
        // The first day keeps the imported side and the second the existing side; saving the first day fails on the plan limit.
        var request = new CurrencyImportResolveConflictsRequestDto
        {
            JobId = jobId,
            Decisions = [new(conflicts[0].ConflictId, PickImported: true, PickExisting: false), new(conflicts[1].ConflictId, PickImported: false, PickExisting: true)],
        };
        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(false);

        using var refused = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{jobId}/resolve", request, ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var open = await Client.GetFromJsonAsync<CurrencyImportJobStatusDto>($"api/transactions/cash/import/jobs/{jobId}", ct);
        Assert.Equal(0, open!.ResolvedConflictCount);
        Assert.All(open.Conflicts.Where(c => !c.Conflict.IsExactMatch), c => Assert.False(c.IsResolved));
        Assert.Equal(AsyncImportJobState.CompletedWithConflicts, open.Status);
        Db.ChangeTracker.Clear();
        Assert.Equal(2, await Db.CurrencyEntries.CountAsync(ct));
    }

    [Fact]
    public async Task ImportDecision_OfAnotherOwnerOrAnotherJobsConflictId_IsNotFoundAndSavesNothing()
    {
        Seed();
        await SeedEntry(_owner, _pln, _day.AddHours(8), 10m);
        await SeedEntry(_owner, _usd, _day.AddHours(8), 10m);
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        var plnConflict = await StartJobWithASurplus(_pln, ct);
        var usdConflict = await StartJobWithASurplus(_usd, ct);
        var rowsBefore = await Db.CurrencyEntries.CountAsync(ct);

        // The conflict id of the caller's own job in another currency does not resolve here.
        using var crossJob = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{plnConflict.JobId}/resolve",
            new CurrencyImportResolveConflictsRequestDto { JobId = plnConflict.JobId, Decisions = [new(usdConflict.ConflictId, true, false)] }, ct);
        Assert.Equal(HttpStatusCode.NotFound, crossJob.StatusCode);

        // Another owner cannot resolve the job even with a valid conflict id.
        Authorize("other", _other, UserRole.User);
        using var foreign = await Client.PostAsJsonAsync($"api/transactions/cash/import/jobs/{plnConflict.JobId}/resolve",
            new CurrencyImportResolveConflictsRequestDto { JobId = plnConflict.JobId, Decisions = [new(plnConflict.ConflictId, true, false)] }, ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        Db.ChangeTracker.Clear();
        Assert.Equal(rowsBefore, await Db.CurrencyEntries.CountAsync(ct));
    }

    private async Task<(Guid JobId, string ConflictId)> StartJobWithASurplus(int currencyId, CancellationToken ct)
    {
        CurrencyEntryImportRecordDto[] rows = [new(_day.AddHours(8), 10m, null, "present"), new(_day.AddHours(8), 10m, null, "surplus")];
        using var start = await Client.PostAsJsonAsync($"{_route}/import?currencyId={currencyId}", rows, ct);
        var jobId = (await start.Content.ReadFromJsonAsync<CurrencyImportJobStartResponseDto>(ct))!.JobId;
        var conflict = Assert.Single((await WaitForJob(jobId, ct)).Conflicts, c => !c.Conflict.IsExactMatch);
        Assert.Equal(1, conflict.Conflict.ExistingMatchCount);
        return (jobId, conflict.ConflictId);
    }

    [Fact]
    public async Task Import_RejectsAnUnknownCurrencyAndAnEmptyBody()
    {
        Seed();
        Authorize("owner", _owner, UserRole.User);
        var ct = TestContext.Current.CancellationToken;
        CurrencyEntryImportRecordDto[] rows = [new(_day, 1m)];

        using var unknown = await Client.PostAsJsonAsync($"{_route}/import?currencyId=999", rows, ct);
        using var omitted = await Client.PostAsJsonAsync($"{_route}/import", rows, ct);
        using var empty = await Client.PostAsJsonAsync($"{_route}/import?currencyId=0", Array.Empty<CurrencyEntryImportRecordDto>(), ct);

        Assert.All(new[] { unknown, omitted, empty }, x => Assert.Equal(HttpStatusCode.BadRequest, x.StatusCode));
    }

    private async Task<CurrencyImportJobStatusDto> WaitForJob(Guid jobId, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var status = await Client.GetFromJsonAsync<CurrencyImportJobStatusDto>($"api/transactions/cash/import/jobs/{jobId}", ct);
            if (status is { IsCompleted: true }) return status;
            await Task.Delay(50, ct);
        }

        throw new TimeoutException("The import job did not finish.");
    }
}
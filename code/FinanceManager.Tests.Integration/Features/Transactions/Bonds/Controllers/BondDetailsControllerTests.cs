using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Models;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Transactions.Bonds.Controllers;

[Trait("Category", "Integration")]
public class BondDetailsControllerTests : ControllerTests, IDisposable
{
    private TestDatabase? _testDatabase;

    public BondDetailsControllerTests(OptionsProvider optionsProvider) : base(optionsProvider)
    {
        // Every bond has a stored currency. Added here because the starting host clears the database.
        _testDatabase!.Context.Currencies.Add(DefaultCurrency.PLN);
        _testDatabase.Context.SaveChanges();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        _testDatabase = new TestDatabase();

        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        services.AddSingleton(_testDatabase!.Context);
    }

    [Fact]
    public async Task Add_CreatesBondDetails()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        BondDetails bond = new()
        {
            Name = "Test Bond",
            Issuer = "Test Issuer",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods =
            [
                new()
                {
                    DateOperator = DateOperator.UntilDate,
                    DateValue = "2028-01-01",
                    Rate = 5.0m
                }
            ]
        };

        // Act
        var result = (await client.Add(bond, TestContext.Current.CancellationToken)).Bond;

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Test Bond", result.Name);
        Assert.Equal("Test Issuer", result.Issuer);
        Assert.Equal(100m, result.UnitValue);
        Assert.True(result.Id > 0);
    }

    [Fact]
    public async Task GetById_ReturnsExistingBond()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        var bond = new BondDetails
        {
            Name = "Get Test Bond",
            Issuer = "Get Issuer",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        };
        var added = (await client.Add(bond, TestContext.Current.CancellationToken)).Bond;

        // Act
        var result = await client.GetById(added!.Id, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(added.Id, result.Id);
        Assert.Equal("Get Test Bond", result.Name);
        Assert.Equal("Get Issuer", result.Issuer);
    }

    [Fact]
    public async Task GetAll_ReturnsAllBonds()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        await client.Add(new BondDetails
        {
            Name = "Bond 1",
            Issuer = "Issuer A",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        }, TestContext.Current.CancellationToken);
        await client.Add(new BondDetails
        {
            Name = "Bond 2",
            Issuer = "Issuer B",
            StartEmissionDate = new DateOnly(2024, 6, 1),
            EndEmissionDate = new DateOnly(2028, 6, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        }, TestContext.Current.CancellationToken);

        // Act
        var result = await client.GetAll(TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Count >= 2);
        Assert.Contains(result, b => b.Name == "Bond 1");
        Assert.Contains(result, b => b.Name == "Bond 2");
    }

    [Fact]
    public async Task GetByIssuer_ReturnsFilteredBonds()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        await client.Add(new BondDetails
        {
            Name = "Treasury Bond 1",
            Issuer = "Ministry of Finance",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        }, TestContext.Current.CancellationToken);
        await client.Add(new BondDetails
        {
            Name = "Treasury Bond 2",
            Issuer = "Ministry of Finance",
            StartEmissionDate = new DateOnly(2024, 3, 1),
            EndEmissionDate = new DateOnly(2028, 3, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        }, TestContext.Current.CancellationToken);
        await client.Add(new BondDetails
        {
            Name = "Corporate Bond",
            Issuer = "Private Company",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2027, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        }, TestContext.Current.CancellationToken);

        // Act
        var result = await Client.GetFromJsonAsync<List<BondDetails>>($"api/BondDetails/by-issuer/{Uri.EscapeDataString("Ministry of Finance")}", TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(2, result.Count);
        Assert.All(result, b => Assert.Equal("Ministry of Finance", b.Issuer));
    }

    [Fact]
    public async Task Update_ModifiesBondDetails()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        var bond = new BondDetails
        {
            Name = "Original Name",
            Issuer = "Original Issuer",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        };
        var added = (await client.Add(bond, TestContext.Current.CancellationToken)).Bond;

        // Act
        var updateCommand = new UpdateBondDetails(added!.Id, "Updated Name", "Updated Issuer", 250m);
        var updateResult = await client.Update(updateCommand, added.Version, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(BondSaveOutcome.Saved, updateResult.Outcome);
        Assert.Equal("Updated Name", updateResult.Bond!.Name);
        var retrieved = await client.GetById(added.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(retrieved);
        Assert.Equal("Updated Name", retrieved.Name);
        Assert.Equal("Updated Issuer", retrieved.Issuer);
        Assert.Equal(250m, retrieved.UnitValue);
    }

    [Fact]
    public async Task Delete_RemovesBondDetails()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        var bond = new BondDetails
        {
            Name = "To Delete",
            Issuer = "Delete Issuer",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods = [new() { DateValue = "2028-01-01", Rate = 0.05m }]
        };
        var added = (await client.Add(bond, TestContext.Current.CancellationToken)).Bond;

        // Act
        var deleteResult = await client.Delete(added!.Id, added.Version, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(BondSaveOutcome.Saved, deleteResult.Outcome);
        var allBonds = await client.GetAll(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(allBonds, b => b.Id == added.Id);
    }

    [Fact]
    public async Task AddCalculationMethod_AddsMethodToBond()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        var bond = new BondDetails
        {
            Name = "Test Bond",
            Issuer = "Test Issuer",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods =
            [
                new()
                {
                    DateOperator = DateOperator.UntilDate,
                    DateValue = "2028-01-01",
                    Rate = 5.0m
                }
            ]
        };
        var added = (await client.Add(bond, TestContext.Current.CancellationToken)).Bond;

        var newMethod = new BondCalculationMethod
        {
            DateOperator = DateOperator.UntilDate,
            DateValue = "2029-01-01",
            Rate = 6.0m
        };

        // Act
        var result = await client.AddCalculationMethod(added!.Id, added.Version, newMethod, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(BondSaveOutcome.Saved, result.Outcome);
        var retrieved = await client.GetById(added.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(retrieved);
        Assert.Equal(2, retrieved.CalculationMethods.Count);
        Assert.Contains(retrieved.CalculationMethods, m => m.DateValue == "2029-01-01" && m.Rate == 6.0m);
    }

    [Fact]
    public async Task RemoveCalculationMethod_RemovesMethodFromBond()
    {
        // Arrange
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        var bond = new BondDetails
        {
            Name = "Test Bond",
            Issuer = "Test Issuer",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
            CalculationMethods =
            [
                new()
                {
                    DateOperator = DateOperator.UntilDate,
                    DateValue = "2028-01-01",
                    Rate = 5.0m
                },
                new()
                {
                    DateOperator = DateOperator.UntilDate,
                    DateValue = "2029-01-01",
                    Rate = 6.0m
                }
            ]
        };
        var added = (await client.Add(bond, TestContext.Current.CancellationToken)).Bond;
        var methodToRemove = added!.CalculationMethods.First();

        // Act
        var result = await client.RemoveCalculationMethod(added.Id, added.Version, methodToRemove.Id, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(BondSaveOutcome.Saved, result.Outcome);
        var retrieved = await client.GetById(added.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(retrieved);
        Assert.Single(retrieved.CalculationMethods);
        Assert.DoesNotContain(retrieved.CalculationMethods, m => m.Id == methodToRemove.Id);
    }

    [Theory]
    [InlineData(99, "2029-01-01")]
    [InlineData(0, "31.12.2029")]
    [InlineData(0, "")]
    public async Task Save_RejectsARateThatCannotBeRead(int dateOperator, string lastDay)
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2028-01-01");
        var method = new BondCalculationMethod { DateOperator = (DateOperator)dateOperator, DateValue = lastDay, Rate = 0.05m };

        using var addMethod = await Client.PostAsJsonAsync($"api/BondDetails/{bond.Id}/calculation-methods?version={bond.Version}", method, Ct);
        using var changeMethod = await Client.PutAsJsonAsync($"api/BondDetails/{bond.Id}/calculation-methods/{bond.CalculationMethods[0].Id}?version={bond.Version}", method, Ct);
        using var addBond = await Client.PostAsJsonAsync("api/BondDetails", NewBond([method]), Ct);

        Assert.All([addMethod, changeMethod, addBond], response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        var stored = Assert.Single(await Bonds.GetAll(Ct));
        Assert.Equal("2028-01-01", Assert.Single(stored.CalculationMethods).DateValue);
    }

    [Fact]
    public async Task Add_RejectsNoRates_AndTwoRatesWithTheSameLastDay()
    {
        Authorize("TestUser", 1, UserRole.Admin);

        Assert.Equal(BondSaveOutcome.Refused, (await Bonds.Add(NewBond([]), Ct)).Outcome);
        Assert.Equal(BondSaveOutcome.Refused, (await Bonds.Add(NewBond([Rate("2028-01-01", 0.05m), Rate("2028-01-01", 0.06m)]), Ct)).Outcome);
        Assert.Empty(await Bonds.GetAll(Ct));
    }

    [Fact]
    public async Task ChangeRate_ReplacesDateAndRateInOneCall_AndKeepsTheOthers()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");
        var changed = bond.CalculationMethods[0];

        var result = await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, changed.Id, Rate("2026-06-30", 0.0425m), Ct);

        Assert.Equal(BondSaveOutcome.Saved, result.Outcome);
        foreach (var stored in new[] { result.Bond!, (await Bonds.GetById(bond.Id, Ct))! })
        {
            Assert.Equal(2, stored.CalculationMethods.Count);
            Assert.Contains(stored.CalculationMethods, x => x.Id == changed.Id && x.DateValue == "2026-06-30" && x.Rate == 0.0425m);
            Assert.Contains(stored.CalculationMethods, x => x.DateValue == "2028-01-01" && x.Rate == 0.05m);
        }
    }

    [Fact]
    public async Task SaveRate_OnTheLastDayOfAnotherRate_IsRefusedAndChangesNothing()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");

        var added = await Bonds.AddCalculationMethod(bond.Id, bond.Version, Rate("2028-01-01", 0.09m), Ct);
        var changed = await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, bond.CalculationMethods[0].Id, Rate("2028-01-01", 0.09m), Ct);

        Assert.All([added, changed], result => Assert.Equal((BondSaveOutcome.Refused, "Another rate already ends on 1 Jan 2028."), (result.Outcome, result.Reason)));
        Assert.Equal([("2027-01-01", 0.05m), ("2028-01-01", 0.05m)],
            (await Bonds.GetById(bond.Id, Ct))!.CalculationMethods.Select(x => (x.DateValue, x.Rate)).Order());
    }

    [Fact]
    public async Task ChangeRate_WithItsOwnLastDay_IsSaved()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");

        var result = await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, bond.CalculationMethods[1].Id, Rate("2028-01-01", 0.09m), Ct);

        Assert.Equal(BondSaveOutcome.Saved, result.Outcome);
    }

    [Fact]
    public async Task RemoveRate_TheLastOne_IsRefused()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2028-01-01");

        var result = await Bonds.RemoveCalculationMethod(bond.Id, bond.Version, bond.CalculationMethods[0].Id, Ct);

        Assert.Equal((BondSaveOutcome.Refused, "A bond needs at least one rate."), (result.Outcome, result.Reason));
        Assert.Single((await Bonds.GetById(bond.Id, Ct))!.CalculationMethods);
    }

    [Fact]
    public async Task ChangeAndRemoveRate_OfAnotherBond_FindNothing()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");
        var other = await AddBond("2027-01-01", "2028-01-01");

        Assert.Equal(BondSaveOutcome.Missing, (await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, other.CalculationMethods[0].Id, Rate("2026-01-01", 1m), Ct)).Outcome);
        Assert.Equal(BondSaveOutcome.Missing, (await Bonds.RemoveCalculationMethod(bond.Id, bond.Version, other.CalculationMethods[0].Id, Ct)).Outcome);
        Assert.Equal(BondSaveOutcome.Missing, (await Bonds.UpdateCalculationMethod(999, "none", 1, Rate("2026-01-01", 1m), Ct)).Outcome);
    }

    [Fact]
    public async Task Delete_ABondWithATransactionOfAnyone_IsRefusedWithAReason()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2028-01-01");
        var entry = new BondEntry(0, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 1m, bond.Id) { UserId = 77 };
        _testDatabase!.Context.BondEntries.Add(entry);
        await _testDatabase.Context.SaveChangesAsync(Ct);

        var refused = await Bonds.Delete(bond.Id, bond.Version, Ct);
        Assert.Equal((BondSaveOutcome.Refused, "This bond has transactions, so it can't be deleted."), (refused.Outcome, refused.Reason));
        Assert.NotNull(await Bonds.GetById(bond.Id, Ct));

        _testDatabase.Context.BondEntries.Remove(entry);
        await _testDatabase.Context.SaveChangesAsync(Ct);
        Assert.Equal(BondSaveOutcome.Saved, (await Bonds.Delete(bond.Id, bond.Version, Ct)).Outcome);
        Assert.Equal(BondSaveOutcome.Missing, (await Bonds.Delete(bond.Id, bond.Version, Ct)).Outcome);
    }

    [Fact]
    public async Task TwoAdministrators_ChangingDifferentFields_KeepBothChanges()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");
        var first = await Bonds.Update(new(bond.Id, bond.Name, "Elm Works", bond.UnitValue), bond.Version, Ct);
        Assert.Equal(BondSaveOutcome.Saved, first.Outcome);

        // The other form still has the old issuer.
        AssertStale(await Bonds.Update(new(bond.Id, bond.Name, bond.Issuer, 130m), bond.Version, Ct));
        Assert.Equal(BondSaveOutcome.Saved, (await Bonds.Update(new(bond.Id, bond.Name, "Elm Works", 130m), first.Bond!.Version, Ct)).Outcome);

        var stored = (await Bonds.GetById(bond.Id, Ct))!;
        Assert.Equal(("Elm Works", 130m), (stored.Issuer, stored.UnitValue));
    }

    [Fact]
    public async Task RateChange_Undo_AndDeletion_AfterAnotherChange_AreRefused()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");
        var rateId = bond.CalculationMethods[0].Id;
        var moved = (await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, rateId, Rate("2026-06-30", 0.05m), Ct)).Bond!;
        // A form opened before that would put the old last day back.
        AssertStale(await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, rateId, Rate("2027-01-01", 0.06m), Ct));

        await Bonds.UpdateCalculationMethod(bond.Id, moved.Version, rateId, Rate("2026-06-30", 0.07m), Ct);
        AssertStale(await Bonds.UpdateCalculationMethod(bond.Id, moved.Version, rateId, Rate("2027-01-01", 0.05m), Ct));
        AssertStale(await Bonds.Delete(bond.Id, moved.Version, Ct));

        Assert.Contains((await Bonds.GetById(bond.Id, Ct))!.CalculationMethods, x => x.Id == rateId && x.DateValue == "2026-06-30" && x.Rate == 0.07m);
    }

    [Theory]
    [InlineData("details")]
    [InlineData("edit rate")]
    [InlineData("add rate")]
    [InlineData("remove rate")]
    public async Task DelayedRequest_AfterRetryAndUndo_LeavesBondRestored(string operation)
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");
        var rate = bond.CalculationMethods[0];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<BondSaveResult> SaveAsync(Task delivery)
        {
            await delivery.WaitAsync(Ct);
            return operation switch
            {
                "details" => await Bonds.Update(new(bond.Id, "Larch 39", bond.Issuer, bond.UnitValue), bond.Version, Ct),
                "edit rate" => await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, rate.Id, Rate(rate.DateValue, 0.06m), Ct),
                "add rate" => await Bonds.AddCalculationMethod(bond.Id, bond.Version, Rate("2029-01-01", 0.06m), Ct),
                _ => await Bonds.RemoveCalculationMethod(bond.Id, bond.Version, rate.Id, Ct),
            };
        }

        // The first delivery outlives the client's timeout. The unchanged reread permits Try again.
        var late = SaveAsync(release.Task);
        Assert.Equal(bond.Version, (await Bonds.GetById(bond.Id, Ct))!.Version);
        var retry = await SaveAsync(Task.CompletedTask);
        Assert.Equal(BondSaveOutcome.Saved, retry.Outcome);
        var saved = retry.Bond!;
        var undo = operation switch
        {
            "details" => await Bonds.Update(new(bond.Id, bond.Name, bond.Issuer, bond.UnitValue), saved.Version, Ct),
            "edit rate" => await Bonds.UpdateCalculationMethod(bond.Id, saved.Version, rate.Id, rate, Ct),
            "add rate" => await Bonds.RemoveCalculationMethod(bond.Id, saved.Version, saved.CalculationMethods.Single(r => r.DateValue == "2029-01-01").Id, Ct),
            _ => await Bonds.AddCalculationMethod(bond.Id, saved.Version, rate, Ct),
        };
        Assert.Equal(BondSaveOutcome.Saved, undo.Outcome);

        release.SetResult();
        var result = await late;
        _testDatabase!.Context.ChangeTracker.Clear();
        var stored = (await Bonds.GetById(bond.Id, Ct))!;
        Assert.Equal(bond.Name, stored.Name);
        Assert.Equal(bond.CalculationMethods.Select(r => (r.DateValue, r.Rate)).Order(), stored.CalculationMethods.Select(r => (r.DateValue, r.Rate)).Order());
        AssertStale(result);
    }

    [Fact]
    public async Task RequestRepeatedAfterSuccess_ChangesNothingMore()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2026-01-01", "2027-01-01", "2028-01-01");
        Func<string, Task<BondSaveResult>>[] requests =
        [
            version => Bonds.Update(new(bond.Id, "Larch 39", bond.Issuer, bond.UnitValue), version, Ct),
            version => Bonds.AddCalculationMethod(bond.Id, version, Rate("2029-01-01", 0.05m), Ct),
            version => Bonds.UpdateCalculationMethod(bond.Id, version, bond.CalculationMethods[1].Id, Rate("2027-01-01", 0.06m), Ct),
            version => Bonds.RemoveCalculationMethod(bond.Id, version, bond.CalculationMethods[0].Id, Ct),
        ];
        foreach (var request in requests)
        {
            var before = (await Bonds.GetById(bond.Id, Ct))!.Version;
            var saved = await request(before);
            Assert.Equal(BondSaveOutcome.Saved, saved.Outcome);
            AssertStale(await request(before));
            Assert.Equal(saved.Bond!.Version, (await Bonds.GetById(bond.Id, Ct))!.Version);
        }
    }

    [Fact]
    public async Task EveryChange_WithoutAVersion_IsRejected()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = await AddBond("2027-01-01", "2028-01-01");
        var (address, method) = ($"api/BondDetails/{bond.Id}", Rate("2030-01-01", 0.05m));

        using var update = await Client.PutAsJsonAsync("api/BondDetails", new UpdateBondDetails(bond.Id, "Larch 39", "Elm Works", 1m), Ct);
        using var delete = await Client.DeleteAsync(address, Ct);
        using var addRate = await Client.PostAsJsonAsync($"{address}/calculation-methods", method, Ct);
        using var changeRate = await Client.PutAsJsonAsync($"{address}/calculation-methods/{bond.CalculationMethods[0].Id}", method, Ct);
        using var removeRate = await Client.DeleteAsync($"{address}/calculation-methods/{bond.CalculationMethods[0].Id}", Ct);

        Assert.All([update, delete, addRate, changeRate, removeRate], response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        Assert.Equal(bond.Version, (await Bonds.GetById(bond.Id, Ct))!.Version);
    }

    private static void AssertStale(BondSaveResult result) =>
        Assert.Equal((BondSaveOutcome.Refused, "This bond was changed in the meantime. Check it and try again."), (result.Outcome, result.Reason));

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task EveryWrite_NeedsAnAdministrator(bool isSignedIn, HttpStatusCode expected)
    {
        if (isSignedIn) Authorize("TestUser", 1, UserRole.User);
        var method = Rate("2030-01-01", 0.05m);

        using var add = await Client.PostAsJsonAsync("api/BondDetails", NewBond([method]), Ct);
        using var update = await Client.PutAsJsonAsync("api/BondDetails", new UpdateBondDetails(1, "Larch 38", "Alder Basin", 1m), Ct);
        using var delete = await Client.DeleteAsync("api/BondDetails/1", Ct);
        using var addRate = await Client.PostAsJsonAsync("api/BondDetails/1/calculation-methods", method, Ct);
        using var changeRate = await Client.PutAsJsonAsync("api/BondDetails/1/calculation-methods/1", method, Ct);
        using var removeRate = await Client.DeleteAsync("api/BondDetails/1/calculation-methods/1", Ct);

        Assert.All([add, update, delete, addRate, changeRate, removeRate], response => Assert.Equal(expected, response.StatusCode));
    }

    [Fact]
    public async Task Read_OlderDataWithUnorderedAndRepeatedLastDays_Works()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var older = NewBond([Rate("2029-01-01", 0.03m), Rate("2027-01-01", 0.01m), Rate("2029-01-01", 0.04m)]);
        older.Currency = _testDatabase!.Context.Currencies.Single();
        _testDatabase.Context.Bonds.Add(older);
        await _testDatabase.Context.SaveChangesAsync(Ct);

        var bond = Assert.Single(await Bonds.GetAll(Ct));
        Assert.Equal(3, bond.CalculationMethods.Count);

        // One of the repeated days can be moved away.
        var result = await Bonds.UpdateCalculationMethod(bond.Id, bond.Version, bond.CalculationMethods[2].Id, Rate("2030-01-01", 0.04m), Ct);
        Assert.Equal(BondSaveOutcome.Saved, result.Outcome);
    }

    [Fact]
    public async Task Read_AnswersWithTheCurrencyOfTheBond()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var bond = NewBond([Rate("2028-01-01", 0.05m)]);
        bond.Currency = new Currency(4711, "XTS", "x");
        _testDatabase!.Context.Currencies.Add(bond.Currency);
        _testDatabase.Context.Bonds.Add(bond);
        await _testDatabase.Context.SaveChangesAsync(Ct);
        _testDatabase.Context.ChangeTracker.Clear();

        Assert.Equal("XTS", Assert.Single(await Bonds.GetAll(Ct)).Currency.ShortName);
        _testDatabase.Context.ChangeTracker.Clear();
        Assert.Equal("XTS", (await Bonds.GetById(bond.Id, Ct))!.Currency.ShortName);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BondDetailsHttpClient Bonds => new(Client);

    private async Task<BondDetails> AddBond(params string[] lastDays) =>
        (await Bonds.Add(NewBond([.. lastDays.Select(day => Rate(day, 0.05m))]), Ct)).Bond!;

    private static BondCalculationMethod Rate(string lastDay, decimal rate) => new() { DateValue = lastDay, Rate = rate };

    private static BondDetails NewBond(List<BondCalculationMethod> rates) => new()
    {
        Name = "Larch 38",
        Issuer = "Alder Basin",
        StartEmissionDate = new DateOnly(2025, 1, 1),
        EndEmissionDate = new DateOnly(2025, 1, 31),
        Type = BondType.InflationBond,
        Currency = DefaultCurrency.PLN,
        CalculationMethods = rates,
    };

    public override void Dispose()
    {
        base.Dispose();
        if (_testDatabase is null)
            return;

        _testDatabase.Dispose();
        _testDatabase = null;
        GC.SuppressFinalize(this);
    }
}
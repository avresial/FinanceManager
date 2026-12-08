using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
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
public class BondDetailsControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider), IDisposable
{
    private TestDatabase? _testDatabase;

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
        var result = await client.Add(bond, TestContext.Current.CancellationToken);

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
            UnitValue = 100m
        };
        var added = await client.Add(bond, TestContext.Current.CancellationToken);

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
            UnitValue = 100m
        }, TestContext.Current.CancellationToken);
        await client.Add(new BondDetails
        {
            Name = "Bond 2",
            Issuer = "Issuer B",
            StartEmissionDate = new DateOnly(2024, 6, 1),
            EndEmissionDate = new DateOnly(2028, 6, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m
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
            UnitValue = 100m
        }, TestContext.Current.CancellationToken);
        await client.Add(new BondDetails
        {
            Name = "Treasury Bond 2",
            Issuer = "Ministry of Finance",
            StartEmissionDate = new DateOnly(2024, 3, 1),
            EndEmissionDate = new DateOnly(2028, 3, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m
        }, TestContext.Current.CancellationToken);
        await client.Add(new BondDetails
        {
            Name = "Corporate Bond",
            Issuer = "Private Company",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2027, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m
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
            UnitValue = 100m
        };
        var added = await client.Add(bond, TestContext.Current.CancellationToken);

        // Act
        var updateCommand = new UpdateBondDetails(added!.Id, "Updated Name", "Updated Issuer", 250m);
        var updateResult = await client.Update(updateCommand, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(updateResult);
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
            UnitValue = 100m
        };
        var added = await client.Add(bond, TestContext.Current.CancellationToken);

        // Act
        var deleteResult = await client.Delete(added!.Id, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(deleteResult);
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
        var added = await client.Add(bond, TestContext.Current.CancellationToken);

        var newMethod = new BondCalculationMethod
        {
            DateOperator = DateOperator.UntilDate,
            DateValue = "2029-01-01",
            Rate = 6.0m
        };

        // Act
        var result = await client.AddCalculationMethod(added!.Id, newMethod, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result);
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
        var added = await client.Add(bond, TestContext.Current.CancellationToken);
        var methodToRemove = added!.CalculationMethods.First();

        // Act
        var result = await client.RemoveCalculationMethod(added.Id, methodToRemove.Id, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result);
        var retrieved = await client.GetById(added.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(retrieved);
        Assert.Single(retrieved.CalculationMethods);
        Assert.DoesNotContain(retrieved.CalculationMethods, m => m.Id == methodToRemove.Id);
    }

    [Fact]
    public async Task Save_RejectsAnUndefinedDateOperator()
    {
        Authorize("TestUser", 1, UserRole.Admin);
        var client = new BondDetailsHttpClient(Client);
        var added = await client.Add(new BondDetails
        {
            Name = "Test Bond",
            Issuer = "Test Issuer",
            StartEmissionDate = new DateOnly(2024, 1, 1),
            EndEmissionDate = new DateOnly(2028, 1, 1),
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
        }, TestContext.Current.CancellationToken);
        var method = new BondCalculationMethod { DateOperator = (DateOperator)99, DateValue = "2028-01-01", Rate = 0.05m };

        using var addMethod = await Client.PostAsJsonAsync($"api/BondDetails/{added!.Id}/calculation-methods", method, TestContext.Current.CancellationToken);
        using var addBond = await Client.PostAsJsonAsync("api/BondDetails", new BondDetails
        {
            Name = "Unsupported",
            Issuer = "Test Issuer",
            Type = BondType.InflationBond,
            Currency = DefaultCurrency.PLN,
            CalculationMethods = [method],
        }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, addMethod.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, addBond.StatusCode);
        var stored = Assert.Single(await client.GetAll(TestContext.Current.CancellationToken), b => b.Id == added.Id);
        Assert.Empty(stored.CalculationMethods);
        Assert.DoesNotContain(await client.GetAll(TestContext.Current.CancellationToken), b => b.Name == "Unsupported");
    }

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
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Administration.Monitoring;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Administration.Controllers;

[Trait("Category", "Integration")]
public class AdministrationUsersControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider), IDisposable
{
    private TestDatabase? _testDatabase;
    private readonly DateTime _nowUtc = DateTime.UtcNow;

    protected override void ConfigureServices(IServiceCollection services)
    {
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        _testDatabase = new TestDatabase();
        services.AddSingleton(_testDatabase!.Context);
    }

    private async Task SeedTestUsers(int userCount = 5)
    {
        for (int i = 1; i <= userCount; i++)
        {
            if (await _testDatabase!.Context.Users.AnyAsync(x => x.Id == i, TestContext.Current.CancellationToken))
                continue;

            _testDatabase.Context.Users.Add(new UserDto
            {
                Id = i,
                Login = $"testuser{i}",
                Password = "hash",
                PricingLevel = PricingLevel.Free,
                UserRole = i == 1 ? UserRole.Admin : UserRole.User,
                CreationDate = _nowUtc.AddDays(-userCount + i)
            });
        }

        await _testDatabase!.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedTestActiveUsers()
    {
        await SeedTestUsers();

        for (int i = 0; i < 10; i++)
        {
            _testDatabase!.Context.ActiveUsers.Add(new ActiveUser
            {
                UserId = 1,
                LoginTime = _nowUtc.AddDays(-i).Date
            });
        }

        await _testDatabase!.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GetNewUsersDaily_WithoutAuth_Throws()
    {
        // Arrange - No authorization
        await SeedTestUsers(10);
        var context = new AdministrationUsersHttpClient(Client);

        // Failed requests must not look like a successful empty chart refresh.
        await Assert.ThrowsAsync<HttpRequestException>(() => context.GetNewUsersDaily());
    }

    [Fact]
    public async Task GetNewUsersDaily_WithAuth_ReturnsData()
    {
        // Arrange
        await SeedTestUsers(10);
        Authorize("AdminUser", 1, UserRole.Admin);

        // Act
        var result = await new AdministrationUsersHttpClient(Client).GetNewUsersDaily();

        // Assert
        Assert.NotNull(result);
        Assert.NotEmpty(result);
    }

    [Fact]
    public async Task GetNewUsersDaily_EmptyDatabase_ReturnsEmptyList()
    {
        // Arrange
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetNewUsersDaily();

        // Assert
        Assert.NotNull(result);
        Assert.All(result, item => Assert.Equal(0m, item.Value));
    }

    [Fact]
    public async Task GetDailyActiveUsers_WithAuth_ReturnsData()
    {
        // Arrange
        await SeedTestActiveUsers();
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetDailyActiveUsers();

        // Assert
        Assert.NotNull(result);
        Assert.NotEmpty(result);
    }

    [Fact]
    public async Task GetTotalTrackedMoney_WithData_ReturnsValue()
    {
        // Arrange
        await SeedTestUsers();
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        _testDatabase!.Context.Currencies.Add(DefaultCurrency.PLN);
        _testDatabase.Context.CurrencyEntries.Add(new CashEntry(1, _nowUtc.AddDays(-10), 12.25m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        var result = await context.GetTotalTrackedMoney();

        // Assert
        Assert.Equal(12.25m, result);
    }

    [Fact]
    public async Task GetTotalTrackedMoney_CountsEntriesThatAreNotLinkedToAnAccount()
    {
        await SeedTestUsers();
        Authorize("AdminUser", 1, UserRole.Admin);
        _testDatabase!.Context.Currencies.Add(DefaultCurrency.PLN);
        _testDatabase.Context.CurrencyEntries.AddRange(
            new CashEntry(0, _nowUtc.AddDays(-10), 20m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(0, _nowUtc.AddDays(-5), -5.5m) { UserId = 2, CurrencyId = DefaultCurrency.PLN.Id });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(14.5m, await new AdministrationUsersHttpClient(Client).GetTotalTrackedMoney());
    }

    [Fact]
    public async Task GetTotalTrackedMoney_NonAdmin_ReturnsNoUsableResponse()
    {
        Authorize("User", 1, UserRole.User);
        Assert.Null(await new AdministrationUsersHttpClient(Client).GetTotalTrackedMoney());
    }

    [Fact]
    public async Task GetUsersCount_WithAuth_ReturnsCorrectCount()
    {
        // Arrange
        await SeedTestUsers(7);
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetUsersCount();

        // Assert
        Assert.Equal(7, result);
    }

    [Fact]
    public async Task GetUsers_WithValidPagination_ReturnsData()
    {
        // Arrange
        await SeedTestUsers(15);
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetUsers(0, 10);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(10, result.Count);
    }

    [Fact]
    public async Task GetUsers_SaysWhoIsAnAdministrator()
    {
        await SeedTestUsers(3);
        Authorize("AdminUser", 1, UserRole.Admin);

        var result = await new AdministrationUsersHttpClient(Client).GetUsers(0, int.MaxValue);

        Assert.Equal([1], result.Where(x => x.UserRole == UserRole.Admin).Select(x => x.UserId));
        Assert.Equal(3, result.Count);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Forbidden)]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    public async Task GetUsers_NotAnAdministrator_IsRefused(bool isSignedIn, HttpStatusCode expected)
    {
        await SeedTestUsers(3);
        if (isSignedIn) Authorize("testuser2", 2, UserRole.User);

        using var response = await Client.GetAsync("api/AdministrationUsers/GetUsers/0/10", TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Changes_ByANonAdministrator_AreRefused()
    {
        await SeedTestUsers(3);
        Authorize("testuser2", 2, UserRole.User);
        var users = new AdministrationUsersHttpClient(Client);

        Assert.False((await users.UpdateRole(3, UserRole.Admin)).IsSaved);
        Assert.False((await users.UpdatePassword(3, "Invented123")).IsSaved);
        Assert.False((await users.Remove(3)).IsSaved);

        var user = await _testDatabase!.Context.Users.AsNoTracking().SingleAsync(x => x.Id == 3, TestContext.Current.CancellationToken);
        Assert.Equal(UserRole.User, user.UserRole);
        Assert.Equal("hash", user.Password);
    }

    [Fact]
    public async Task GetUsers_WithSecondPage_ReturnsRemainingData()
    {
        // Arrange
        await SeedTestUsers(15);
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetUsers(10, 10);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(5, result.Count);
    }

    [Fact]
    public async Task GetUsers_WithInvalidRecordIndex_ReturnsEmptyList()
    {
        // Arrange
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetUsers(-1, 10);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetUsers_WithInvalidRecordsCount_ReturnsEmptyList()
    {
        // Arrange
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetUsers(0, 0);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetUsers_WithNegativeRecordsCount_ReturnsEmptyList()
    {
        // Arrange
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetUsers(0, -5);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetUsers_EmptyDatabase_ReturnsEmptyList()
    {
        // Arrange
        Authorize("AdminUser", 1, UserRole.Admin);
        var context = new AdministrationUsersHttpClient(Client);

        // Act
        var result = await context.GetUsers(0, 10);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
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
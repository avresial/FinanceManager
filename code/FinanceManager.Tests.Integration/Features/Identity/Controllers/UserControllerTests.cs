using FinanceManager.Application.Identity;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Features.Administration.Controllers;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public class UserControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider), IDisposable
{
    private const int _testUserId = 42;
    private const string _testUserName = "happyuser";
    private const string _testUserPassword = "oldpassword";
    private TestDatabase? _testDatabase;

    protected override void ConfigureServices(IServiceCollection services)
    {
        // Replace real DbContext with test in-memory context (similar to AdministrationUsersControllerTests)
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        _testDatabase = new TestDatabase();
        services.AddSingleton(_testDatabase.Context);

        // IUserPlanVerifier is still mocked for simplicity (only happy path capacity needed)
        var planVerifierMock = new Mock<IUserPlanVerifier>();
        planVerifierMock.Setup(x => x.GetUsedRecordsCapacity(_testUserId)).ReturnsAsync(5);
        services.AddSingleton(planVerifierMock.Object);
    }

    private async Task SeedUser()
    {
        if (_testDatabase is null) return;
        if (await _testDatabase.Context.Users.AnyAsync(x => x.Id == _testUserId, TestContext.Current.CancellationToken)) return;

        _testDatabase.Context.Users.Add(new UserDto
        {
            Id = _testUserId,
            Login = _testUserName,
            Password = PasswordEncryptionProvider.EncryptPassword(_testUserPassword), // original password before update
            PricingLevel = PricingLevel.Basic,
            UserRole = UserRole.User,
            CreationDate = DateTime.UtcNow
        });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Add_ReturnsOkTrue()
    {
        // arrange (empty DB ensures login does not exist yet)
        AddUser cmd = new("happyuser@example.com", "password", PricingLevel.Basic);
        var userClient = new UserHttpClient(Client);

        // act
        var result = await userClient.AddUser(cmd);

        // assert
        Assert.True(result);
    }

    [Fact]
    public async Task Add_DuplicateLogin_ReturnsConflict()
    {
        // arrange: register once into the empty DB
        const string email = "dupe@example.com";
        AddUser cmd = new(email, "password", PricingLevel.Basic, "First", null);
        Assert.True(await new UserHttpClient(Client).AddUser(cmd));

        // act: register the same login again
        using var response = await Client.PostAsJsonAsync($"{Client.BaseAddress}api/User/Add", cmd, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Add_WithNames_PersistsFirstAndLastName()
    {
        // arrange (empty DB ensures login does not exist yet)
        Assert.NotNull(_testDatabase);
        const string email = "happyuser@example.com";
        AddUser cmd = new(email, "password", PricingLevel.Basic, "Happy", "User");
        var userClient = new UserHttpClient(Client);

        // act
        var result = await userClient.AddUser(cmd);

        // assert
        Assert.True(result);
        var persisted = await _testDatabase!.Context.Users
            .FirstAsync(u => u.Login == email, TestContext.Current.CancellationToken);
        Assert.Equal("Happy", persisted.FirstName);
        Assert.Equal("User", persisted.LastName);
    }

    [Fact]
    public async Task Add_RequestedPremiumPlan_StillCreatesFreeUser()
    {
        const string email = "free-registration@example.com";

        using var response = await Client.PostAsJsonAsync(
            "api/User/Add", new AddUser(email, "password", PricingLevel.Premium), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var persisted = await _testDatabase!.Context.Users.SingleAsync(
            user => user.Login == email, TestContext.Current.CancellationToken);
        Assert.Equal(PricingLevel.Free, persisted.PricingLevel);
    }

    [Fact]
    public async Task Get_ReturnsUser()
    {
        // arrange
        await SeedUser();
        Authorize(_testUserName, _testUserId, UserRole.User);
        var userClient = new UserHttpClient(Client);

        // act
        var user = await userClient.GetUser(_testUserId);

        // assert
        Assert.NotNull(user);
        Assert.Equal(_testUserId, user!.UserId);
        Assert.Equal(_testUserName, user.Login);
    }

    [Fact]
    public async Task Get_ForOtherUser_ReturnsForbidden()
    {
        await SeedUser();
        Authorize("otheruser", _testUserId + 1, UserRole.User);

        var response = await Client.GetAsync($"{Client.BaseAddress}api/User/Get/{_testUserId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetRecordCapacity_ReturnsCapacity()
    {
        // arrange
        await SeedUser();
        Authorize(_testUserName, _testUserId, UserRole.Admin);
        var userClient = new UserHttpClient(Client);

        // act
        var capacity = await userClient.GetRecordCapacity(_testUserId);

        // assert
        Assert.NotNull(capacity);
        Assert.True(capacity!.TotalCapacity > 0);
        Assert.Equal(5, capacity.UsedCapacity);
    }

    [Fact]
    public async Task GetRecordCapacity_ForOwnUser_ReturnsCapacity()
    {
        await SeedUser();
        Authorize(_testUserName, _testUserId, UserRole.User);

        var capacity = await new UserHttpClient(Client).GetRecordCapacity(_testUserId);

        Assert.NotNull(capacity);
        Assert.True(capacity!.TotalCapacity > 0);
        Assert.Equal(5, capacity.UsedCapacity);
    }

    [Fact]
    public async Task GetRecordCapacity_ForOtherUser_ReturnsForbidden()
    {
        await SeedUser();
        Authorize("otheruser", _testUserId + 1, UserRole.User);

        var response = await Client.GetAsync($"{Client.BaseAddress}api/User/GetRecordCapacity/{_testUserId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UpdatePassword_ReturnsOkTrue_AndPasswordChanged()
    {
        // arrange
        await SeedUser();
        Authorize(_testUserName, _testUserId, UserRole.User);
        UpdatePassword cmd = new(_testUserId, "newpassword", _testUserPassword);
        Assert.NotNull(_testDatabase);
        var originalPassword = (await _testDatabase!.Context.Users.FirstAsync(u => u.Id == _testUserId, TestContext.Current.CancellationToken)).Password;

        // act
        var result = await new UserHttpClient(Client).UpdatePassword(cmd);

        // assert http success abstraction
        Assert.True(result);

        // verify password changed in persistence layer
        var updatedPassword = (await _testDatabase.Context.Users.FirstAsync(u => u.Id == _testUserId, TestContext.Current.CancellationToken)).Password;
        Assert.NotEqual(originalPassword, updatedPassword);
        Assert.False(string.IsNullOrWhiteSpace(updatedPassword));
    }

    [Fact]
    public async Task UpdatePricingPlan_ReturnsForbiddenForAdminAndUserWithoutChangingPlan()
    {
        // arrange
        await SeedUser();
        Authorize(_testUserName, _testUserId, UserRole.Admin);
        Assert.NotNull(_testDatabase);
        var originalPricing = (await _testDatabase!.Context.Users
            .FirstAsync(u => u.Id == _testUserId, TestContext.Current.CancellationToken)).PricingLevel;
        Assert.Equal(PricingLevel.Basic, originalPricing); // seeded value

        UpdatePricingPlan cmd = new(_testUserId, PricingLevel.Premium);

        ClearAuthorization();
        using var anonymousResponse = await Client.PutAsJsonAsync(
            "api/User/UpdatePricingPlan", cmd, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        Authorize(_testUserName, _testUserId, UserRole.Admin);
        using var adminResponse = await Client.PutAsJsonAsync(
            "api/User/UpdatePricingPlan", cmd, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, adminResponse.StatusCode);

        Authorize(_testUserName, _testUserId, UserRole.User);
        using var userResponse = await Client.PutAsJsonAsync(
            "api/User/UpdatePricingPlan", cmd, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, userResponse.StatusCode);

        Assert.Equal(PricingLevel.Basic, (await _testDatabase.Context.Users
            .FirstAsync(u => u.Id == _testUserId, TestContext.Current.CancellationToken)).PricingLevel);
    }

    [Fact]
    public async Task UpdateUserRole_AddsAdminAccessWithoutRemovingUserAccess()
    {
        await SeedUser();
        Authorize("admin", 1, UserRole.Admin);

        var result = await new AdministrationUsersHttpClient(Client).UpdateRole(_testUserId, UserRole.Admin);

        Assert.True(result.IsSaved);
        var updatedUser = await _testDatabase!.Context.Users
            .SingleAsync(user => user.Id == _testUserId, TestContext.Current.CancellationToken);
        Assert.Equal(UserRole.Admin, updatedUser.UserRole);
        Assert.Equal([nameof(UserRole.User), nameof(UserRole.Admin)], updatedUser.UserRole.GetAssignedRoles());
    }

    [Fact]
    public async Task UpdatePreferredBenchmark_AcceptsOnlyExistingInvestmentListings()
    {
        await SeedUser();
        Authorize(_testUserName, _testUserId, UserRole.User);
        const long listingId = 981;
        _testDatabase!.Context.AssetListings.Add(new AssetListing
        {
            Id = listingId,
            AssetId = 91,
            Ticker = "VWCE",
            ExchangeMic = "XETR",
            ExchangeName = "Xetra",
            TradingCurrency = "EUR",
            IsActive = true
        });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var client = new UserHttpClient(Client);

        Assert.False(await client.UpdatePreferredBenchmark(new(_testUserId, listingId + 1)));
        Assert.True(await client.UpdatePreferredBenchmark(new(_testUserId, listingId)));

        var user = await client.GetUser(_testUserId);
        Assert.Equal(listingId, user?.PreferredBenchmarkListingId);
    }

    [Fact]
    public async Task Delete_ReturnsOkTrue()
    {
        // arrange
        await SeedUser();
        Authorize(_testUserName, _testUserId, UserRole.Admin);

        // act
        var result = await new UserHttpClient(Client).Delete(_testUserId);

        // assert
        Assert.True(result);
    }

    [Fact]
    public async Task Delete_RemovesTheUsersOwnedEntries_AndKeepsOtherUsersData()
    {
        // arrange: one entry without an account for the deleted user and one for somebody else
        await SeedUser();
        var context = _testDatabase!.Context;
        context.CurrencyEntries.AddRange(
            new FinanceManager.Domain.Transactions.Cash.Entities.CashEntry(0, DateTime.UtcNow, 10m) { UserId = _testUserId, CurrencyId = 0 },
            new FinanceManager.Domain.Transactions.Cash.Entities.CashEntry(0, DateTime.UtcNow, 20m) { UserId = _testUserId + 1, CurrencyId = 0 });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Authorize(_testUserName, _testUserId, UserRole.Admin);

        // act
        Assert.True(await new UserHttpClient(Client).Delete(_testUserId));

        // assert
        Assert.False(await context.Users.AnyAsync(x => x.Id == _testUserId, TestContext.Current.CancellationToken));
        Assert.Equal([_testUserId + 1], await context.CurrencyEntries.Select(x => x.UserId).ToListAsync(TestContext.Current.CancellationToken));
    }

    public override void Dispose()
    {
        base.Dispose();
        _testDatabase?.Dispose();
        _testDatabase = null;
        GC.SuppressFinalize(this);
    }
}
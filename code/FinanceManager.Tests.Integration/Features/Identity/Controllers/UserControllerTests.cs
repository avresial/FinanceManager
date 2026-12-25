using FinanceManager.Application.Identity;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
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
    // Eight characters: a password set before the 12-character rule.
    private const string _testUserPassword = "old-8chr";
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
        AddUser cmd = new("happyuser@example.com", "long-password", PricingLevel.Basic);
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
        AddUser cmd = new(email, "long-password", PricingLevel.Basic, "First", null);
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
        AddUser cmd = new(email, "long-password", PricingLevel.Basic, "Happy", "User");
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
            "api/User/Add", new AddUser(email, "long-password", PricingLevel.Premium), TestContext.Current.CancellationToken);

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
        UpdatePassword cmd = new(_testUserId, "new-long-password", _testUserPassword);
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

    [Theory]
    [InlineData(11, HttpStatusCode.BadRequest)]
    [InlineData(12, HttpStatusCode.OK)]
    [InlineData(128, HttpStatusCode.OK)]
    [InlineData(129, HttpStatusCode.BadRequest)]
    public async Task Add_AsksForTwelveCharacters(int length, HttpStatusCode expected)
    {
        AddUser cmd = new("length@example.com", new string('p', length), PricingLevel.Free);

        using var response = await Client.PostAsJsonAsync("api/User/Add", cmd, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(UserRole.User, 11, HttpStatusCode.BadRequest)]
    [InlineData(UserRole.User, 12, HttpStatusCode.OK)]
    [InlineData(UserRole.Admin, 11, HttpStatusCode.BadRequest)]
    [InlineData(UserRole.Admin, 12, HttpStatusCode.OK)]
    public async Task UpdatePassword_AsksForTwelveCharactersOfTheNewOneOnly(UserRole role, int length, HttpStatusCode expected)
    {
        await SeedUser();
        Authorize(_testUserName, _testUserId, role);
        UpdatePassword cmd = new(_testUserId, new string('p', length), role == UserRole.User ? _testUserPassword : null);

        using var response = await Client.PutAsJsonAsync("api/User/UpdatePassword", cmd, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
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

    [Fact]
    public async Task Administrator_CannotRemoveOrDemoteThemselves_WhenAnotherExists()
    {
        await SeedUsers(UserRole.Admin, 1, 2);
        Authorize("admin1", 1, UserRole.Admin);

        await AssertRefused(client => client.Remove(1), "You cannot remove your own account while you are an administrator.");
        await AssertRefused(client => client.UpdateRole(1, UserRole.User), "You cannot take away your own administrator role.");

        Assert.Equal([1, 2], await AdministratorIds());
    }

    [Fact]
    public async Task LastAdministrator_CannotBeRemovedOrDemoted_WithATokenOlderThanTheRole()
    {
        await SeedUsers(UserRole.Admin, 1);
        await SeedUsers(UserRole.User, 2);
        Authorize("admin2", 2, UserRole.Admin); // Demoted since the token was issued.

        await AssertRefused(client => client.Remove(1), "The last administrator cannot be removed.");
        await AssertRefused(client => client.UpdateRole(1, UserRole.User), "The last administrator cannot lose the administrator role.");

        Assert.Equal([1], await AdministratorIds());
    }

    [Fact]
    public async Task Refusal_IsAConflict()
    {
        await SeedUsers(UserRole.Admin, 1);
        Authorize("admin1", 1, UserRole.Admin);
        var ct = TestContext.Current.CancellationToken;

        using var delete = await Client.DeleteAsync("api/User/Delete/1", ct);
        using var demote = await Client.PutAsJsonAsync("api/User/UpdateUserRole", new UpdateUserRole(1, UserRole.User), ct);

        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
    }

    [Fact]
    public async Task Administrator_CanDemoteAndRemoveAnotherAdministrator()
    {
        await SeedUsers(UserRole.Admin, 1, 2, 3);
        Authorize("admin1", 1, UserRole.Admin);
        var client = new AdministrationUsersHttpClient(Client);

        Assert.True((await client.UpdateRole(2, UserRole.User)).IsSaved);
        Assert.True((await client.Remove(3)).IsSaved);

        Assert.Equal([1], await AdministratorIds());
    }

    [Fact]
    public async Task LastAdministrator_CanBeSavedAsAdministratorAgain()
    {
        await SeedUsers(UserRole.Admin, 1);
        Authorize("admin1", 1, UserRole.Admin);

        Assert.True((await new AdministrationUsersHttpClient(Client).UpdateRole(1, UserRole.Admin)).IsSaved);
    }

    [Theory]
    [InlineData(UserRole.User)]
    [InlineData(UserRole.Admin)] // Demoted since the token was issued.
    public async Task OrdinaryUser_CanRemoveTheirOwnAccount(UserRole tokenRole)
    {
        await SeedUsers(UserRole.Admin, 1);
        await SeedUsers(UserRole.User, 2);
        Authorize("user2", 2, tokenRole);

        Assert.True(await new UserHttpClient(Client).Delete(2));
        Assert.False(await _testDatabase!.Context.Users.AnyAsync(x => x.Id == 2, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PromotedUser_CannotRemoveTheirOwnAccount_WithATokenOlderThanTheRole()
    {
        await SeedUsers(UserRole.Admin, 1, 2);
        Authorize("admin2", 2, UserRole.User);

        var refusal = await Assert.ThrowsAsync<AdministratorProtectedException>(() => new UserHttpClient(Client).Delete(2));
        Assert.StartsWith("You cannot remove your own account while you are an administrator.", refusal.Message);
    }

    private async Task AssertRefused(Func<AdministrationUsersHttpClient, Task<AdminSaveResult>> change, string reason)
    {
        var result = await change(new(Client));
        Assert.False(result.IsSaved);
        Assert.StartsWith(reason, result.Reason);
    }

    private Task<List<int>> AdministratorIds() => _testDatabase!.Context.Users
        .Where(x => x.UserRole == UserRole.Admin).Select(x => x.Id).Order().ToListAsync(TestContext.Current.CancellationToken);

    private async Task SeedUsers(UserRole role, params int[] ids)
    {
        _testDatabase!.Context.Users.AddRange(ids.Select(id => new UserDto
        {
            Id = id,
            Login = $"invented{id}@example.test",
            Password = "hash",
            UserRole = role,
            CreationDate = DateTime.UtcNow
        }));
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public override void Dispose()
    {
        base.Dispose();
        _testDatabase?.Dispose();
        _testDatabase = null;
        GC.SuppressFinalize(this);
    }
}
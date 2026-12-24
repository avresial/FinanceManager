using FinanceManager.Application.Identity.Users;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Repositories;
using Microsoft.Extensions.Logging;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class UsersServiceTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock = new();
    private readonly Mock<ICacheInvalidator> _cacheInvalidatorMock = new();
    private readonly Mock<ILogger<UsersService>> _loggerMock = new();
    private readonly UsersService _usersService;

    public UsersServiceTests() => _usersService = new UsersService(_userRepositoryMock.Object, _cacheInvalidatorMock.Object, _loggerMock.Object);

    [Fact]
    public async Task DeleteUser_RemovesUserAndInvalidatesTheirCache()
    {
        var userId = 1;
        _userRepositoryMock.Setup(repo => repo.RemoveUser(userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await _usersService.DeleteUser(userId, userId, TestContext.Current.CancellationToken);

        Assert.True(result);
        _userRepositoryMock.Verify(repo => repo.RemoveUser(userId, It.IsAny<CancellationToken>()), Times.Once);
        _cacheInvalidatorMock.Verify(cache => cache.InvalidateUser(userId, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task DeleteUser_UserDoesNotExist_ReturnsFalseAndLeavesCacheAlone()
    {
        _userRepositoryMock.Setup(repo => repo.RemoveUser(1, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _usersService.DeleteUser(1, 1, TestContext.Current.CancellationToken);

        Assert.False(result);
        _cacheInvalidatorMock.Verify(cache => cache.InvalidateUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteUser_CacheInvalidationFails_StillReportsTheCommittedDelete()
    {
        _userRepositoryMock.Setup(repo => repo.RemoveUser(1, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _cacheInvalidatorMock.Setup(cache => cache.InvalidateUser(1, It.IsAny<CancellationToken>())).Throws(new InvalidOperationException("cache down"));

        Assert.True(await _usersService.DeleteUser(1, 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeleteUser_RepositoryFailure_Propagates()
    {
        _userRepositoryMock.Setup(repo => repo.RemoveUser(1, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("db"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _usersService.DeleteUser(1, 1, TestContext.Current.CancellationToken));
        _cacheInvalidatorMock.Verify(cache => cache.InvalidateUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(1, true, "your own account")]
    [InlineData(1, false, "last administrator")]
    [InlineData(2, false, "last administrator")]
    public async Task DeleteUser_ProtectedAdministrator_IsRefused(int callerId, bool hasOtherAdministrator, string reason)
    {
        SetupUser(1, UserRole.Admin, hasOtherAdministrator);

        var refusal = await Assert.ThrowsAsync<AdministratorProtectedException>(() => _usersService.DeleteUser(1, callerId, TestContext.Current.CancellationToken));

        Assert.Contains(reason, refusal.Message);
        _userRepositoryMock.Verify(repo => repo.RemoveUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(UserRole.Admin, 2)]
    [InlineData(UserRole.User, 2)]
    [InlineData(UserRole.User, 1)]
    public async Task DeleteUser_AnotherAdministratorOrOrdinaryUser_IsRemoved(UserRole role, int callerId)
    {
        SetupUser(1, role, hasOtherAdministrator: true);
        _userRepositoryMock.Setup(repo => repo.RemoveUser(1, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Assert.True(await _usersService.DeleteUser(1, callerId, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1, true, "your own administrator role")]
    [InlineData(1, false, "last administrator")]
    [InlineData(2, false, "last administrator")]
    public async Task UpdateRole_ProtectedAdministrator_IsRefused(int callerId, bool hasOtherAdministrator, string reason)
    {
        SetupUser(1, UserRole.Admin, hasOtherAdministrator);

        var refusal = await Assert.ThrowsAsync<AdministratorProtectedException>(() => _usersService.UpdateRole(1, UserRole.User, callerId, TestContext.Current.CancellationToken));

        Assert.Contains(reason, refusal.Message);
        _userRepositoryMock.Verify(repo => repo.UpdateRole(It.IsAny<int>(), It.IsAny<UserRole>()), Times.Never);
    }

    [Theory]
    [InlineData(UserRole.Admin, UserRole.User, 2, true)]
    [InlineData(UserRole.Admin, UserRole.Admin, 1, false)]
    [InlineData(UserRole.User, UserRole.Admin, 2, true)]
    [InlineData(UserRole.User, UserRole.User, 1, true)]
    public async Task UpdateRole_AllowedChange_IsSaved(UserRole current, UserRole requested, int callerId, bool hasOtherAdministrator)
    {
        SetupUser(1, current, hasOtherAdministrator);
        _userRepositoryMock.Setup(repo => repo.UpdateRole(1, requested)).ReturnsAsync(true);

        Assert.True(await _usersService.UpdateRole(1, requested, callerId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LastTwoAdministratorsRemoveAndDemoteEachOtherAtTheSameMoment_OneStays()
    {
        HashSet<int> administrators = [1, 2];
        _userRepositoryMock.Setup(repo => repo.GetUser(It.IsAny<int>()))
            .ReturnsAsync((int id) => NewUser(id, administrators.Contains(id) ? UserRole.Admin : UserRole.User));
        _userRepositoryMock.Setup(repo => repo.HasOtherAdministrator(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(async (int id, CancellationToken _) =>
            {
                var hasOther = administrators.Any(x => x != id);
                await Task.Delay(50, TestContext.Current.CancellationToken); // Leaves room for the other request to check as well.
                return hasOther;
            });
        _userRepositoryMock.Setup(repo => repo.RemoveUser(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CancellationToken _) => administrators.Remove(id));
        _userRepositoryMock.Setup(repo => repo.UpdateRole(It.IsAny<int>(), UserRole.User))
            .ReturnsAsync((int id, UserRole _) => administrators.Remove(id));
        var otherRequest = new UsersService(_userRepositoryMock.Object, _cacheInvalidatorMock.Object, _loggerMock.Object);

        var remove = _usersService.DeleteUser(1, 2, TestContext.Current.CancellationToken);
        var demote = otherRequest.UpdateRole(2, UserRole.User, 1, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<AdministratorProtectedException>(() => Task.WhenAll(remove, demote));
        Assert.Single(administrators);
    }

    private void SetupUser(int userId, UserRole role, bool hasOtherAdministrator)
    {
        _userRepositoryMock.Setup(repo => repo.GetUser(userId)).ReturnsAsync(NewUser(userId, role));
        _userRepositoryMock.Setup(repo => repo.HasOtherAdministrator(userId, It.IsAny<CancellationToken>())).ReturnsAsync(hasOtherAdministrator);
    }

    private static User NewUser(int userId, UserRole role) =>
        new() { UserId = userId, Login = $"user{userId}@example.test", UserRole = role, CreationDate = DateTime.UtcNow };
}
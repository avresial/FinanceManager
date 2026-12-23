using Blazored.LocalStorage;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Domain.Identity.Entities;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Shared.Services;

[Trait("Category", "Unit")]
public class TransactionPresenceCacheServiceTests
{
    private static UserSession User(int id) => new() { UserId = id, UserName = "user", Password = string.Empty, UserRole = UserRole.User };

    [Fact]
    public async Task GetCachedSnapshotAsync_EvictsASnapshotFromAnOlderSchema()
    {
        // The snapshot shape changed (accounts removed, HasTransactions added), so one cached by an older schema must not paint.
        var backend = new TransactionPresenceTestBackend();
        backend.Storage.Setup(x => x.GetItemAsync<TransactionPresenceSnapshot>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<TransactionPresenceSnapshot?>(new TransactionPresenceSnapshot
            {
                SchemaVersion = TransactionPresenceSnapshot.CurrentSchemaVersion - 1,
                UserId = 5,
                FetchedAtUtc = DateTime.UtcNow,
                HasTransactions = true,
            }));

        Assert.Null(await backend.CreateService().GetCachedSnapshotAsync(5));
        backend.Storage.Verify(x => x.RemoveItemAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetCachedSnapshotAsync_ReturnsASnapshotFromTheCurrentSchema()
    {
        var backend = new TransactionPresenceTestBackend();
        backend.Storage.Setup(x => x.GetItemAsync<TransactionPresenceSnapshot>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<TransactionPresenceSnapshot?>(new TransactionPresenceSnapshot { UserId = 5, FetchedAtUtc = DateTime.UtcNow }));

        Assert.NotNull(await backend.CreateService().GetCachedSnapshotAsync(5));
    }

    [Fact]
    public async Task GetCachedSnapshotAsync_ReadsTheV2KeyOnly_SoAV1SnapshotIsNeverUsed()
    {
        var backend = new TransactionPresenceTestBackend();

        await backend.CreateService().GetCachedSnapshotAsync(5);

        backend.Storage.Verify(x => x.GetItemAsync<TransactionPresenceSnapshot>("nav-menu-cache-v2:5", It.IsAny<CancellationToken>()), Times.Once);
        backend.Storage.Verify(x => x.GetItemAsync<TransactionPresenceSnapshot>("nav-menu-cache-v1:5", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task RefreshAsync_ComputesHasTransactionsFromTheExistenceProbe(int transactionCount, bool expected)
    {
        var backend = new TransactionPresenceTestBackend(transactionCount: transactionCount);

        var snapshot = await backend.CreateService().RefreshAsync(User(5));

        Assert.Equal(expected, snapshot.HasTransactions);
        Assert.Equal("api/TransactionLog/Exists/5", Assert.Single(backend.Requests));
        backend.Storage.Verify(x => x.SetItemAsync("nav-menu-cache-v2:5", snapshot, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TransactionsChanged_DropsTheEntry_SoDeletingTheLastTransactionIsNoticed()
    {
        var backend = new TransactionPresenceTestBackend(transactionCount: 1);
        backend.LoginService.Setup(x => x.GetLoggedUser()).ReturnsAsync(User(5));
        var service = backend.CreateService();
        await service.RefreshAsync(User(5));

        await service.OnTransactionsChangedAsync();

        Assert.Null(await service.GetCachedSnapshotAsync(5));
        backend.Storage.Verify(x => x.RemoveItemAsync("nav-menu-cache-v2:5", It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task TransactionsChanged_NeverThrows()
    {
        var backend = new TransactionPresenceTestBackend();
        backend.LoginService.Setup(x => x.GetLoggedUser()).ThrowsAsync(new InvalidOperationException());

        await backend.CreateService().OnTransactionsChangedAsync();
    }
}
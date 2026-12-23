using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Shared.Repositories;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Transactions.Shared.Repositories;

[Trait("Category", "Unit")]
public class CachedTransactionEntryRepositoryTests
{
    private const int _accountId = 7;
    private const int _userId = 42;
    private static readonly DateTime _date = new(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);

    private static CashEntry Entry(long entryId = 1, decimal value = 100m) =>
        new(entryId, _date, value) { UserId = _userId };

    // -------------------------------------------------------------------------
    // Every write path invalidates the owning user's cache
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Add_InvalidatesOwnersCache()
    {
        var inner = new Mock<ITransactionEntryRepository<CashEntry>>();
        inner.Setup(r => r.Add(
                It.IsAny<CashEntry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var invalidator = new Mock<ICacheInvalidator>();
        var sut = new CachedTransactionEntryRepository<CashEntry>(inner.Object, invalidator.Object);

        await sut.Add(Entry(), cancellationToken: TestContext.Current.CancellationToken);

        invalidator.Verify(i => i.InvalidateUser(_userId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddBatch_InvalidatesOwnersCache_OncePerUser()
    {
        var inner = new Mock<ITransactionEntryRepository<CashEntry>>();
        inner.Setup(r => r.Add(
                It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var invalidator = new Mock<ICacheInvalidator>();
        var sut = new CachedTransactionEntryRepository<CashEntry>(inner.Object, invalidator.Object);

        await sut.Add([Entry(1), Entry(2), Entry(3)], cancellationToken: TestContext.Current.CancellationToken);

        invalidator.Verify(i => i.InvalidateUser(_userId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateBatch_InvalidatesOwnersCache_Once_EvenWhenTheSaveFails()
    {
        var inner = new Mock<ITransactionEntryRepository<CashEntry>>();
        inner.SetupSequence(r => r.UpdateByOwner(_userId, It.IsAny<IReadOnlyCollection<CashEntry>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(2)
            .ThrowsAsync(new InvalidOperationException());
        var invalidator = new Mock<ICacheInvalidator>();
        var sut = new CachedTransactionEntryRepository<CashEntry>(inner.Object, invalidator.Object);

        Assert.Equal(2, await sut.UpdateByOwner(_userId, [Entry(1), Entry(2)], TestContext.Current.CancellationToken));
        invalidator.Verify(i => i.InvalidateUser(_userId, It.IsAny<CancellationToken>()), Times.Once);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.UpdateByOwner(_userId, [Entry(1)], TestContext.Current.CancellationToken));
        invalidator.Verify(i => i.InvalidateUser(_userId, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AddLabels_InvalidatesTheOwnerDirectly_ForLinkedAndUnlinkedEntries()
    {
        var inner = new Mock<ITransactionEntryRepository<CashEntry>>();
        inner.Setup(r => r.AddLabels(_userId, It.IsAny<IEnumerable<(long, int)>>(), It.IsAny<CancellationToken>())).ReturnsAsync(2);
        var invalidator = new Mock<ICacheInvalidator>();
        // The resolver knows no account at all: an unlinked entry must still be invalidated through its owner.
        var sut = new CachedTransactionEntryRepository<CashEntry>(inner.Object, invalidator.Object);

        var added = await sut.AddLabels(_userId, [(11, 3), (12, 3)], TestContext.Current.CancellationToken);

        Assert.Equal(2, added);
        invalidator.Verify(i => i.InvalidateUser(_userId, It.IsAny<CancellationToken>()), Times.Once);
        inner.Verify(r => r.GetByIds(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddLabels_WithoutNewAssignments_LeavesTheCacheAlone()
    {
        var inner = new Mock<ITransactionEntryRepository<CashEntry>>();
        inner.Setup(r => r.AddLabels(_userId, It.IsAny<IEnumerable<(long, int)>>(), It.IsAny<CancellationToken>())).ReturnsAsync(0);
        var invalidator = new Mock<ICacheInvalidator>();
        var sut = new CachedTransactionEntryRepository<CashEntry>(inner.Object, invalidator.Object);

        await sut.AddLabels(_userId, [(11, 3)], TestContext.Current.CancellationToken);

        invalidator.Verify(i => i.InvalidateUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetByIds_PassesTheOwnerStraightThrough()
    {
        var inner = new Mock<ITransactionEntryRepository<CashEntry>>();
        inner.Setup(r => r.GetByIds(_userId, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>())).ReturnsAsync([Entry(11)]);
        var sut = new CachedTransactionEntryRepository<CashEntry>(inner.Object, Mock.Of<ICacheInvalidator>());

        var entries = await sut.GetByIds(_userId, [11], TestContext.Current.CancellationToken);

        Assert.Equal(11, Assert.Single(entries).EntryId);
        inner.Verify(r => r.GetByIds(_userId, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetPostingDateRangeByOwner_PassesThrough_WithoutInvalidating()
    {
        var inner = new Mock<ITransactionEntryRepository<CashEntry>>();
        inner.Setup(r => r.GetPostingDateRangeByOwner(_userId, 3, It.IsAny<CancellationToken>())).ReturnsAsync((_date, _date.AddDays(9)));
        var invalidator = new Mock<ICacheInvalidator>();
        var sut = new CachedTransactionEntryRepository<CashEntry>(inner.Object, invalidator.Object);

        var range = await sut.GetPostingDateRangeByOwner(_userId, 3, TestContext.Current.CancellationToken);

        Assert.Equal((_date, _date.AddDays(9)), range);
        invalidator.VerifyNoOtherCalls();
    }
}
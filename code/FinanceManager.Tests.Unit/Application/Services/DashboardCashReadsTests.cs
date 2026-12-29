using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class DashboardCashReadsTests
{
    private static readonly DateTime _start = new(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddHours(11);

    [Fact]
    public async Task ValueRange_ReusesOnlyTheSameOwnerAndExactRange()
    {
        var ct = TestContext.Current.CancellationToken;
        var reader = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        var expected = new OwnerLedgerRange([], [new(1, 123, _end, 9m)]);
        reader.Setup(x => x.GetValueRange(1, _start, _end, ct)).ReturnsAsync(expected);
        reader.Setup(x => x.GetValueRange(2, _start, _end, ct)).ReturnsAsync(OwnerLedgerRange.Empty);
        reader.Setup(x => x.GetValueRange(1, _start, _end.AddTicks(-1), ct)).ReturnsAsync(OwnerLedgerRange.Empty);
        reader.Setup(x => x.GetValueRange(1, _start.AddTicks(1), _end, ct)).ReturnsAsync(OwnerLedgerRange.Empty);
        var reads = new DashboardCashReads();

        Assert.Same(expected, await reads.GetValueRange(reader.Object, 1, _start, _end, ct));
        Assert.Same(expected, await reads.GetValueRange(reader.Object, 1, _start, _end, ct));
        reader.Verify(x => x.GetValueRange(1, _start, _end, ct), Times.Once);
        Assert.Empty((await reads.GetValueRange(reader.Object, 2, _start, _end, ct)).Points);
        Assert.Empty((await reads.GetValueRange(reader.Object, 1, _start, _end.AddTicks(-1), ct)).Points);
        Assert.Empty((await reads.GetValueRange(reader.Object, 1, _start.AddTicks(1), _end, ct)).Points);
    }

    [Fact]
    public async Task EndingPositions_RespectCancellationAndReadAgainInTheNextOverview()
    {
        var ct = TestContext.Current.CancellationToken;
        var reader = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        reader.SetupSequence(x => x.GetPositions(1, _end, ct))
            .ThrowsAsync(new TimeoutException())
            .ReturnsAsync([new(1, -3m, _end, null)])
            .ReturnsAsync([new(1, 10m, _end, _end)]);
        reader.Setup(x => x.GetPositions(1, _end.AddTicks(-1), ct)).ReturnsAsync([]);
        reader.Setup(x => x.GetPositions(2, _end, ct)).ReturnsAsync([]);
        var reads = new DashboardCashReads();

        await Assert.ThrowsAsync<TimeoutException>(() => reads.GetPositions(reader.Object, 1, _end, ct));
        Assert.Equal(-3m, Assert.Single(await reads.GetPositions(reader.Object, 1, _end, ct)).Value);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reads.GetPositions(reader.Object, 1, _end, canceled.Token));
        Assert.Equal(-3m, Assert.Single(await reads.GetPositions(reader.Object, 1, _end, ct)).Value);
        Assert.Empty(await reads.GetPositions(reader.Object, 1, _end.AddTicks(-1), ct));
        Assert.Empty(await reads.GetPositions(reader.Object, 2, _end, ct));
        Assert.Equal(10m, Assert.Single(await new DashboardCashReads().GetPositions(reader.Object, 1, _end, ct)).Value);
        reader.Verify(x => x.GetPositions(1, _end, ct), Times.Exactly(3));
    }
}
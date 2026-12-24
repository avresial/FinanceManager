using FinanceManager.Application.Transactions.Bonds.Details;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Transactions.Bonds.Details;

[Trait("Category", "Unit")]
public class BondServiceTests
{
    private readonly Mock<IBondDetailsRepository> _bonds = new();
    private readonly BondDetails _bond = new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31),
        [new() { Id = 1, DateValue = "2026-12-31", Rate = 0.01m }, new() { Id = 2, DateValue = "2027-12-31", Rate = 0.02m }]);

    public BondServiceTests()
    {
        _bonds.Setup(x => x.InOneStepAsync(It.IsAny<Func<Task<BondDetails?>>>(), It.IsAny<CancellationToken>())).Returns((Func<Task<BondDetails?>> change, CancellationToken _) => change());
        _bonds.Setup(x => x.InOneStepAsync(It.IsAny<Func<Task<bool>>>(), It.IsAny<CancellationToken>())).Returns((Func<Task<bool>> change, CancellationToken _) => change());
        _bonds.Setup(x => x.GetByIdAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(_bond);
        _bonds.Setup(x => x.UpdateAsync(_bond, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _bonds.Setup(x => x.DeleteAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(true);
    }

    [Fact]
    public async Task Update_SavesDateAndRateTogether_InOneStep()
    {
        await Service.UpdateCalculationMethodAsync(7, 1, new() { Id = 99, DateValue = "2025-12-31", Rate = 0.05m }, _ct);

        Assert.Equal([(1, "2025-12-31", 0.05m), (2, "2027-12-31", 0.02m)], _bond.CalculationMethods.Select(x => (x.Id, x.DateValue, x.Rate)));
        _bonds.Verify(x => x.UpdateAsync(_bond, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddAndUpdate_OnTheLastDayOfAnotherRate_AreRefused_AndNothingIsSaved()
    {
        BondCalculationMethod method = new() { DateValue = "2027-12-31", Rate = 0.05m };

        await Assert.ThrowsAsync<BondChangeRefusedException>(() => Service.AddCalculationMethodAsync(7, method, _ct));
        await Assert.ThrowsAsync<BondChangeRefusedException>(() => Service.UpdateCalculationMethodAsync(7, 1, method, _ct));

        Assert.Equal([0.01m, 0.02m], _bond.CalculationMethods.Select(x => x.Rate));
        _bonds.Verify(x => x.UpdateAsync(It.IsAny<BondDetails>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Remove_KeepsTheLastRate()
    {
        Assert.NotNull(await Service.RemoveCalculationMethodAsync(7, 1, _ct));

        await Assert.ThrowsAsync<BondChangeRefusedException>(() => Service.RemoveCalculationMethodAsync(7, 2, _ct));

        Assert.Equal(2, Assert.Single(_bond.CalculationMethods).Id);
    }

    [Fact]
    public async Task Delete_WithTransactions_IsRefused_AndNothingIsDeleted()
    {
        _bonds.Setup(x => x.HasTransactionsAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await Assert.ThrowsAsync<BondChangeRefusedException>(() => Service.DeleteAsync(7, _ct));
        _bonds.Verify(x => x.DeleteAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);

        _bonds.Setup(x => x.HasTransactionsAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        Assert.True(await Service.DeleteAsync(7, _ct));
    }

    private static CancellationToken _ct => TestContext.Current.CancellationToken;

    private BondService Service => new(_bonds.Object);
}
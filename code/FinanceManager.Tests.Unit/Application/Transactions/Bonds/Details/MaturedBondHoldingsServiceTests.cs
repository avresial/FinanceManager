using FinanceManager.Application.Transactions.Bonds.Details;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Transactions.Bonds.Details;

[Trait("Category", "Unit")]
public class MaturedBondHoldingsServiceTests
{
    private static readonly DateTime _now = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
    private const int _guest = -7;

    [Fact]
    public async Task GetAsync_RequiresAPositiveHoldingAndACompleteScheduleEndingByToday()
    {
        var ct = TestContext.Current.CancellationToken;
        var reader = new Mock<IBondTransactionReader>();
        reader.Setup(x => x.GetPositions(_guest, _now, ct)).ReturnsAsync(
        [
            .. Enumerable.Range(1, 6).Select(id => new OwnerLedgerPosition(id, 1.25m, _now.AddYears(-1), _now.AddYears(-1))),
            new(7, 0m, _now, null),
            new(8, -1m, _now, null)
        ]);
        var definitions = new Mock<IBondDetailsRepository>(MockBehavior.Strict);
        definitions.Setup(x => x.GetByIdsAsync(It.Is<IReadOnlyCollection<int>>(ids => ids.Order().SequenceEqual(Enumerable.Range(1, 6))), ct))
            .ReturnsAsync(
            [
                Bond(1, new BondCalculationMethod { DateValue = "2026-03-10" }),
                Bond(2, new BondCalculationMethod { DateValue = "2026-03-11" }),
                Bond(3),
                Bond(4, new BondCalculationMethod { DateValue = "2026-03-01" }, new BondCalculationMethod { DateValue = "invalid" }),
                Bond(5, new BondCalculationMethod { DateOperator = (DateOperator)999, DateValue = "2026-03-01" }),
                // Definition 6 was deleted.
            ]);
        var service = new MaturedBondHoldingsService(reader.Object, definitions.Object, Mock.Of<IDateTimeProvider>(x => x.UtcNow == _now));

        var holding = Assert.Single(await service.GetAsync(_guest, ct));

        Assert.Equal(new MaturedBondHoldingDto(1, "Bond 1", 1.25m, new DateOnly(2026, 3, 10)), holding);
    }

    private static BondDetails Bond(int id, params BondCalculationMethod[] methods) =>
        new($"Bond {id}", "Issuer", new(2024, 1, 1), new(2024, 2, 1), [.. methods]) { Id = id };
}
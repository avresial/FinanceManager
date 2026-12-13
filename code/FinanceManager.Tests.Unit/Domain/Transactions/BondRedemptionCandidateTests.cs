using FinanceManager.Domain.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Tests.Unit.Domain.Transactions;

[Trait("Category", "Unit")]
public class BondRedemptionCandidateTests
{
    private const int _bondDetailsId = 7;
    private static readonly DateTime _day = new(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    private static OwnerLedgerPoint Point(long entryId, DateTime posting, decimal change) => new(_bondDetailsId, entryId, posting, change);

    [Fact]
    public void Find_OneHundredthRemaining_IncreasesTheSale()
    {
        var entries = new[] { Point(1, _day, 0.34m), Point(2, _day.AddHours(1), 0.34m), Point(3, _day.AddHours(2), -0.67m) };

        var candidate = BondRedemptionCandidate.Find(entries);

        Assert.Equal(new BondRedemptionCandidate(_bondDetailsId, 3, _day.AddHours(2), 0.67m, 0.01m), candidate);
        Assert.Equal(0.68m, candidate!.CorrectedSaleUnits);
    }

    [Fact]
    public void Find_OneHundredthShort_ReducesTheSale()
    {
        var entries = new[] { Point(1, _day, 0.33m), Point(2, _day.AddHours(1), 0.33m), Point(3, _day.AddHours(2), -0.67m) };

        var candidate = BondRedemptionCandidate.Find(entries);

        Assert.Equal(new BondRedemptionCandidate(_bondDetailsId, 3, _day.AddHours(2), 0.67m, -0.01m), candidate);
        Assert.Equal(0.66m, candidate!.CorrectedSaleUnits);
    }

    [Fact]
    public void Find_SaleClosingThePositionExactly_ProposesNothing()
    {
        var entries = new[] { Point(1, _day, 0.34m), Point(2, _day.AddHours(1), 0.34m), Point(3, _day.AddHours(2), -0.68m) };

        Assert.Null(BondRedemptionCandidate.Find(entries));
    }

    [Fact]
    public void Find_WithoutAnySale_ProposesNothing()
    {
        Assert.Null(BondRedemptionCandidate.Find([]));
        Assert.Null(BondRedemptionCandidate.Find([Point(1, _day, 0.34m), Point(2, _day.AddHours(1), 0.34m)]));
    }

    [Fact]
    public void Find_ResidualWiderThanTheCycleTolerance_ProposesNothing()
    {
        // The 0.08 residual is far outside the 0.015 budget of the cycle's three rows.
        var entries = new[] { Point(1, _day, 0.34m), Point(2, _day.AddHours(1), 0.34m), Point(3, _day.AddHours(2), -0.60m) };

        Assert.Null(BondRedemptionCandidate.Find(entries));
    }

    [Fact]
    public void Find_SaleAfterAPriorOversell_LeavesThePositionOpenAndIsNotProposed()
    {
        // A 0.01 remainder fits the tolerance, but a prior sale oversold the same position.
        var entries = new[]
        {
            Point(1, _day, 1.00m), Point(2, _day.AddHours(1), -1.10m),
            Point(3, _day.AddHours(2), 0.44m), Point(4, _day.AddHours(3), 0.34m), Point(5, _day.AddHours(4), -0.67m),
        };

        Assert.Null(BondRedemptionCandidate.Find(entries));
    }

    [Fact]
    public void Find_ProposalWouldOverflowTheSaleColumn_ProposesNothing()
    {
        const decimal maximum = 9_999_999_999_999_999.99m;
        Assert.Null(BondRedemptionCandidate.Find([Point(1, _day, maximum), Point(2, _day, 0.01m), Point(3, _day, -maximum)]));
    }

    [Fact]
    public void Find_AnEarlierOversellStopsMatteringAfterAnExactClose()
    {
        var candidate = BondRedemptionCandidate.Find([Point(1, _day, -1m), Point(2, _day, 1m),
            Point(3, _day, 0.68m), Point(4, _day, -0.67m)]);

        Assert.Equal(0.68m, candidate?.CorrectedSaleUnits);
    }

    [Fact]
    public void Find_ToleranceDoesNotCarryFromAClosedCycle_ProposesNothing()
    {
        // Only the last three entries count toward the threshold.
        var entries = Enumerable.Range(1, 20).Select(i => Point(i, _day.AddHours(i), 0.05m))
            .Append(Point(21, _day.AddHours(21), -1.00m))
            .Append(Point(22, _day.AddHours(22), 0.34m))
            .Append(Point(23, _day.AddHours(23), 0.34m))
            .Append(Point(24, _day.AddHours(24), -0.63m))
            .ToList();

        Assert.Null(BondRedemptionCandidate.Find(entries));
    }
}
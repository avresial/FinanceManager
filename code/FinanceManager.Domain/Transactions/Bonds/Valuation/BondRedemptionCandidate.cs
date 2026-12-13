using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Domain.Transactions.Bonds.Valuation;

/// <summary>A possible rounding difference in the last sale. Only the owner can say if this was a full redemption.</summary>
public sealed record BondRedemptionCandidate(
    int BondDetailsId,
    long SaleEntryId,
    DateTime PostingDate,
    decimal SaleUnits,
    decimal ResidualUnits)
{
    // Sale quantities are positive magnitudes. A negative residual reduces an oversold quantity.
    public decimal CorrectedSaleUnits => SaleUnits + ResidualUnits;

    /// <summary>Inspect one owner's entries for one bond, ordered by posting date then entry id.</summary>
    public static BondRedemptionCandidate? Find(IReadOnlyList<OwnerLedgerPoint> entries)
    {
        if (entries.Count < 2 || entries[^1].ValueChange >= 0m) return null;
        var last = entries[^1];

        var balance = 0m;
        var cycleRows = 0;
        var oversold = false;
        for (var i = 0; i < entries.Count - 1; i++)
        {
            balance += entries[i].ValueChange;
            cycleRows++;
            if (balance < 0m) oversold = true;
            // Earlier closed positions contribute no rounding allowance to this one.
            if (balance == 0m)
            {
                cycleRows = 0;
                oversold = false;
            }
        }

        // The entire proposed sale must fit a single decimal(18, 2) ledger row.
        if (oversold || balance <= 0m || balance > 9_999_999_999_999_999.99m || !BondEntry.HasStorableUnits(balance))
            return null;

        var residual = balance + last.ValueChange;
        // Two-decimal storage could have rounded each entry by up to half a unit of the last place.
        if (residual == 0m || Math.Abs(residual) > 0.005m * (cycleRows + 1)) return null;

        return new BondRedemptionCandidate(last.PartitionId, last.EntryId, last.PostingDate, -last.ValueChange, residual);
    }
}
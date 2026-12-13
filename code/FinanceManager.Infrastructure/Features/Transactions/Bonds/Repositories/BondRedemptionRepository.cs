using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;

internal sealed class BondRedemptionRepository(AppDbContext context) : IBondRedemptionRepository
{
    public async Task<IReadOnlyList<BondRedemptionCandidate>> GetCandidatesAsync(int userId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // This owner-requested report covers the whole ledger, independent of the visible feed range.
        var points = await Points(userId).ToListAsync(cancellationToken);
        List<BondRedemptionCandidate> candidates = [];
        foreach (var group in points.GroupBy(point => point.PartitionId))
            if (BondRedemptionCandidate.Find([.. group]) is { } candidate)
                candidates.Add(candidate);
        return candidates;
    }

    public async Task<bool> TryCorrectAsync(int userId, BondRedemptionCandidate reviewed, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // Include the whole position in the concurrency check. A new purchase, or an edit to an earlier
        // posting, can invalidate the proposal even when the sale itself is unchanged.
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        var points = await Points(userId, reviewed.BondDetailsId).ToListAsync(cancellationToken);
        var current = BondRedemptionCandidate.Find(points);
        if (current is null || current != reviewed) return false;

        var sale = await context.BondEntries.SingleOrDefaultAsync(e => e.UserId == userId &&
            e.EntryId == current.SaleEntryId && e.BondDetailsId == current.BondDetailsId, cancellationToken);
        if (sale is null) return false;

        sale.ValueChange = -current.CorrectedSaleUnits;
        await context.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private IQueryable<OwnerLedgerPoint> Points(int userId, int? bondId = null)
    {
        var entries = context.BondEntries.AsNoTracking().Where(e => e.UserId == userId);
        if (bondId is int id) entries = entries.Where(e => e.BondDetailsId == id);
        return entries.OrderBy(e => e.BondDetailsId).ThenBy(e => e.PostingDate).ThenBy(e => e.EntryId)
            .Select(e => new OwnerLedgerPoint(e.BondDetailsId, e.EntryId, e.PostingDate, e.ValueChange));
    }
}
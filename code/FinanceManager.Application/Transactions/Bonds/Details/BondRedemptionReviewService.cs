using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Valuation;

namespace FinanceManager.Application.Transactions.Bonds.Details;

public sealed class BondRedemptionReviewService(
    IBondRedemptionRepository redemptions,
    IBondDetailsRepository definitions,
    IDateTimeProvider clock)
{
    public async Task<IReadOnlyList<BondRedemptionCandidateDto>> GetAsync(int ownerId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var candidates = (await redemptions.GetCandidatesAsync(ownerId, ct))
            .Where(c => c.PostingDate <= now).OrderByDescending(c => c.PostingDate).ThenByDescending(c => c.SaleEntryId).ToList();
        if (candidates.Count == 0) return [];

        var bonds = await definitions.GetByIdsAsync([.. candidates.Select(c => c.BondDetailsId)], ct);
        var names = bonds.ToDictionary(b => b.Id, b => b.Name);
        return [.. candidates.Select(c => new BondRedemptionCandidateDto(c.BondDetailsId,
            names.GetValueOrDefault(c.BondDetailsId) ?? $"Bond {c.BondDetailsId}", c.SaleEntryId,
            c.PostingDate, c.SaleUnits, c.ResidualUnits, c.CorrectedSaleUnits))];
    }

    public Task<bool> ConfirmAsync(int ownerId, long entryId, ConfirmBondRedemptionRequest request, CancellationToken ct)
    {
        if (!request.ConfirmFullRedemption || request.PostingDate > clock.UtcNow) return Task.FromResult(false);
        var reviewed = new BondRedemptionCandidate(request.BondDetailsId, entryId, request.PostingDate, request.SaleUnits, request.ResidualUnits);
        return redemptions.TryCorrectAsync(ownerId, reviewed, ct);
    }
}
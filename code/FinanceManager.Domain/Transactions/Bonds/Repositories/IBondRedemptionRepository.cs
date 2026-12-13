using FinanceManager.Domain.Transactions.Bonds.Valuation;

namespace FinanceManager.Domain.Transactions.Bonds.Repositories;

public interface IBondRedemptionRepository
{
    Task<IReadOnlyList<BondRedemptionCandidate>> GetCandidatesAsync(int userId, CancellationToken cancellationToken);

    /// <summary>Rechecks the owner's ledger and changes only the units of the final sale if the reviewed candidate still matches.</summary>
    Task<bool> TryCorrectAsync(int userId, BondRedemptionCandidate reviewed, CancellationToken cancellationToken);
}
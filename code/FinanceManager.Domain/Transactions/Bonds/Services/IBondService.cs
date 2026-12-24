using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;

namespace FinanceManager.Domain.Transactions.Bonds.Services;

/// <summary>
/// Changes to a stored bond, each saved in one step and answered with the bond as it is stored afterwards, or null
/// when the bond or the rate does not exist. A bond keeps at least one rate, and no two rates end on the same day.
/// Every change names the <see cref="BondDetails.Version"/> it is based on, and is refused with
/// <see cref="BondChangeRefusedException"/> when the bond has changed since, or is being changed at the same moment.
/// </summary>
public interface IBondService
{
    Task<BondDetails?> UpdateDetailsAsync(UpdateBondDetails details, string version, CancellationToken cancellationToken = default);
    /// <exception cref="BondChangeRefusedException">Another rate ends on the same day.</exception>
    Task<BondDetails?> AddCalculationMethodAsync(int bondDetailsId, string version, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default);
    /// <exception cref="BondChangeRefusedException">Another rate ends on the same day.</exception>
    Task<BondDetails?> UpdateCalculationMethodAsync(int bondDetailsId, string version, int calculationMethodId, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default);
    /// <exception cref="BondChangeRefusedException">It is the only rate of the bond.</exception>
    Task<BondDetails?> RemoveCalculationMethodAsync(int bondDetailsId, string version, int calculationMethodId, CancellationToken cancellationToken = default);
    /// <summary>False when the bond does not exist.</summary>
    /// <exception cref="BondChangeRefusedException">A transaction of any owner uses the bond.</exception>
    Task<bool> DeleteAsync(int bondDetailsId, string version, CancellationToken cancellationToken = default);
}
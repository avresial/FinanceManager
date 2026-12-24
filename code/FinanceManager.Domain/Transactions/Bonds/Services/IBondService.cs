using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;

namespace FinanceManager.Domain.Transactions.Bonds.Services;

/// <summary>
/// Changes to the rates of a bond, each saved in one step and answered with the bond as it is stored afterwards, or null
/// when the bond or the rate does not exist. A bond keeps at least one rate, and no two rates end on the same day.
/// Every change is also refused with <see cref="BondChangeRefusedException"/> when it collides with another one.
/// </summary>
public interface IBondService
{
    /// <exception cref="BondChangeRefusedException">Another rate ends on the same day.</exception>
    Task<BondDetails?> AddCalculationMethodAsync(int bondDetailsId, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default);
    /// <exception cref="BondChangeRefusedException">Another rate ends on the same day.</exception>
    Task<BondDetails?> UpdateCalculationMethodAsync(int bondDetailsId, int calculationMethodId, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default);
    /// <exception cref="BondChangeRefusedException">It is the only rate of the bond.</exception>
    Task<BondDetails?> RemoveCalculationMethodAsync(int bondDetailsId, int calculationMethodId, CancellationToken cancellationToken = default);
    /// <summary>False when the bond does not exist.</summary>
    /// <exception cref="BondChangeRefusedException">A transaction of any owner uses the bond.</exception>
    Task<bool> DeleteAsync(int bondDetailsId, CancellationToken cancellationToken = default);
}
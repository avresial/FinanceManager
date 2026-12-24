using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;

namespace FinanceManager.Domain.Transactions.Bonds.Repositories;

public interface IBondDetailsRepository
{
    Task<BondDetails?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>
    /// Resolves bond names for a set of ids in one query. Missing ids are omitted so callers can retain
    /// the dashboard's existing fallback description for deleted bond details.
    /// </summary>
    Task<IReadOnlyDictionary<int, string>> GetNamesByIdsAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken = default);
    /// <summary>
    /// Resolves full, detached (no-tracking) bond definitions for a set of ids in one query. Missing ids are
    /// omitted so callers can retain their existing fallback for deleted bond details.
    /// </summary>
    Task<IReadOnlyList<BondDetails>> GetByIdsAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken = default);
    IAsyncEnumerable<BondDetails> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BondDetails>> GetByIssuerAsync(string issuer, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetIssuersAsync(CancellationToken cancellationToken = default);
    /// <summary>Whether a transaction of any owner uses the bond.</summary>
    Task<bool> HasTransactionsAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>
    /// Runs a change that first checks what is stored, so that no other change to the same rows can come between. When two
    /// changes collide, the database makes one wait or fail; a failed one has changed nothing.
    /// </summary>
    /// <exception cref="BondChangeRefusedException">The change collided with another one.</exception>
    Task<T> InOneStepAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken = default);
    Task<int> AddAsync(BondDetails bond, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(BondDetails bond, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default);
}
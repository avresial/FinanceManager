using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Domain.Identity.Repositories;

public interface IUserRepository
{
    Task<int> GetUsersCount();
    Task<(User User, string PasswordHash)?> GetCredentials(string login, CancellationToken cancellationToken);
    Task<bool> TryUpgradePasswordHash(int userId, string expectedHash, string upgradedHash, CancellationToken cancellationToken);
    Task<User?> GetUser(string login);
    Task<User?> GetUser(int id);
    IAsyncEnumerable<User> GetUsers(DateTime startDate, DateTime endDate);
    IAsyncEnumerable<User> GetUsers(int recordIndex, int recordsCount);
    IAsyncEnumerable<int> GetUsersIds(int recordIndex, int recordsCount);
    Task<IReadOnlyList<int>> GetUserIdsWithFinancialEntries(CancellationToken cancellationToken);
    Task<bool> UpdatePreferredCurrency(int userId, int currencyId);
    Task<bool> UpdatePreferredBenchmark(int userId, long? assetListingId);
    Task<bool> UpdateRole(int userId, UserRole userRole);

    /// <summary>Whether anyone besides <paramref name="userId"/> is an administrator.</summary>
    Task<bool> HasOtherAdministrator(int userId, CancellationToken cancellationToken = default);
    Task<bool> AddUser(string login, string password, PricingLevel pricingLevel, UserRole userRole, string? firstName = null, string? lastName = null);

    /// <summary>
    /// Reads the persisted login-throttling state for an account, or <c>null</c> when no such account exists.
    /// Returning <c>null</c> for unknown logins lets callers avoid tracking (and thereby enumerating) accounts
    /// that were never registered.
    /// </summary>
    Task<LoginThrottlingState?> GetLoginThrottlingState(string login);

    /// <summary>
    /// Atomically increments the consecutive failed-login counter for an account and returns the new value, or
    /// <c>null</c> when the account does not exist. The increment must be a single, race-free operation so that
    /// concurrent failed logins cannot lose updates and delay the lockout.
    /// </summary>
    Task<int?> IncrementFailedLoginAttempts(string login);

    /// <summary>
    /// Locks an account until <paramref name="lockoutEndUtc"/> and clears its failed-attempt counter, so that once
    /// the lockout lapses a fresh threshold of failures is required to lock it again. Returns <c>false</c> when the
    /// account does not exist.
    /// </summary>
    Task<bool> LockAccount(string login, DateTime lockoutEndUtc);

    /// <summary>
    /// Clears the failed-attempt counter and any active lockout for an account. Returns <c>false</c> when the
    /// account does not exist.
    /// </summary>
    Task<bool> ResetLoginThrottling(string login);

    /// <summary>
    /// Inserts a user with an explicit id. Intended for ephemeral guest sandboxes where the id is chosen by the
    /// session store ahead of any persistence and cannot be reassigned by an identity column.
    /// </summary>
    Task<bool> AddUserWithId(int userId, string login, string password, PricingLevel pricingLevel, UserRole userRole, string? firstName = null, string? lastName = null);

    /// <summary>
    /// Deletes the user and everything they own (entries and trades linked to an account or not, legacy accounts, alerts, insights,
    /// rules, subscriptions and tokens) in one transaction. Shared labels and audit rows (gift codes, active-user history) stay.
    /// Returns <c>false</c> when the user does not exist.
    /// </summary>
    Task<bool> RemoveUser(int userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The distinct preferred-currency ids across all users, resolved in a single grouped query.
    /// Feeds the startup currency backfill, which must cover every currency a portfolio is valued in
    /// without enumerating users one by one.
    /// </summary>
    Task<IReadOnlyList<int>> GetDistinctPreferredCurrencyIds(CancellationToken ct = default);
}
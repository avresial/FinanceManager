using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;

namespace FinanceManager.Domain.Identity.Services;

public interface IUserService
{
    event Action<User>? OnUserChangeEvent;

    Task<bool> AddUser(string login, string password, PricingLevel pricingLevel, string? firstName = null, string? lastName = null);
    Task<User?> GetUser(int userId);
    Task<RecordCapacity?> GetRecordCapacity(int userId);

    /// <exception cref="AdministratorProtectedException">The server refused; the message is its reason.</exception>
    Task<bool> Delete(int userId);
    Task<bool> UpdatePassword(int userId, string newPassword, string? currentPassword = null);
    void NotifyUserChanged(User user);
    Task<bool> UpdatePreferredCurrency(int userId, int currencyId);
    Task<bool> UpdatePreferredBenchmark(int userId, long? assetListingId);

    /// <exception cref="AdministratorProtectedException">The server refused; the message is its reason.</exception>
    Task<bool> UpdateRole(int userId, UserRole userRole);

}
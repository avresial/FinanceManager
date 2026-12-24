using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Identity.Users;

public class UsersService(IUserRepository userRepository, ICacheInvalidator cacheInvalidator, ILogger<UsersService> logger)
{
    // Keeps the check and the change together, so two requests at the same moment cannot remove the last two administrators.
    // It covers one running host; several hosts on one database would need a database lock.
    private static readonly SemaphoreSlim _administratorChangeLock = new(1, 1);

    /// <exception cref="AdministratorProtectedException">The user is the last administrator, or the administrator who asks.</exception>
    public async Task<bool> DeleteUser(int userId, int callerId, CancellationToken cancellationToken = default)
    {
        await _administratorChangeLock.WaitAsync(cancellationToken);
        try
        {
            await ThrowIfProtectedAdministrator(userId, callerId,
                "The last administrator cannot be removed. Make someone else an administrator first.",
                "You cannot remove your own account while you are an administrator. Ask another administrator to take the role away first.",
                cancellationToken);
            if (!await userRepository.RemoveUser(userId, cancellationToken)) return false;
        }
        finally
        {
            _administratorChangeLock.Release();
        }

        // The delete is committed, so a cache failure must not turn it into an error, and a cancelled request must still bust the cache.
        try
        {
            await cacheInvalidator.InvalidateUser(userId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Deleted user {UserId} but could not invalidate their cached data.", userId);
        }

        return true;
    }

    /// <returns><c>false</c> when the user does not exist.</returns>
    /// <exception cref="AdministratorProtectedException">The role would be taken from the last administrator, or from the administrator who asks.</exception>
    public async Task<bool> UpdateRole(int userId, UserRole userRole, int callerId, CancellationToken cancellationToken = default)
    {
        await _administratorChangeLock.WaitAsync(cancellationToken);
        try
        {
            if (userRole != UserRole.Admin)
                await ThrowIfProtectedAdministrator(userId, callerId,
                    "The last administrator cannot lose the administrator role. Make someone else an administrator first.",
                    "You cannot take away your own administrator role. Ask another administrator to do it.",
                    cancellationToken);

            return await userRepository.UpdateRole(userId, userRole);
        }
        finally
        {
            _administratorChangeLock.Release();
        }
    }

    // Reads the stored role: a token can be older than the role of its owner.
    private async Task ThrowIfProtectedAdministrator(int userId, int callerId, string lastAdministratorReason, string ownAccountReason, CancellationToken cancellationToken)
    {
        if ((await userRepository.GetUser(userId))?.UserRole != UserRole.Admin) return;

        if (!await userRepository.HasOtherAdministrator(userId, cancellationToken))
            throw new AdministratorProtectedException(lastAdministratorReason);
        if (userId == callerId)
            throw new AdministratorProtectedException(ownAccountReason);
    }
}
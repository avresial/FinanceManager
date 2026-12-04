using FinanceManager.Application.Identity.Users;

namespace FinanceManager.Application.Transactions.Import;

// Transaction imports share the owner’s entry limit.
public class ImportEntryLimitValidator(IUserPlanVerifier userPlanVerifier)
{
    public const string LimitExceededMessage = "Plan does not allow importing this many entries.";

    public Task<bool> IsWithinPlanLimit(int userId, int entryCount) => userPlanVerifier.CanAddMoreEntries(userId, entryCount);

    public async Task EnsureWithinPlanLimit(int userId, int entryCount)
    {
        if (!await IsWithinPlanLimit(userId, entryCount))
            throw new InvalidOperationException(LimitExceededMessage);
    }
}
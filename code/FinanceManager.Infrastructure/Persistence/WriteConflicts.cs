using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FinanceManager.Infrastructure.Persistence;

internal static class WriteConflicts
{
    /// <summary>
    /// Whether the database gave up this transaction because another one touched the same rows, so nothing of it was saved.
    /// Entity Framework wraps the error differently for a read, a save and a commit, so every inner exception is looked at.
    /// </summary>
    public static bool IsWriteConflict(this Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbUpdateConcurrencyException
                or PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected }
                // Chosen as the victim of a deadlock, and the update conflict of snapshot isolation.
                or SqlException { Number: 1205 or 3960 }) return true;
        }

        return false;
    }

    /// <summary>Whether a save was refused because a unique key it needs is already used.</summary>
    public static bool IsDuplicateKey(this Exception exception) => exception is DbUpdateException
    {
        InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } or SqlException { Number: 2601 or 2627 }
    };
}
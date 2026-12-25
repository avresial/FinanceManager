using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FinanceManager.Infrastructure.Persistence;

internal static class ForeignKeyViolations
{
    /// <summary>Whether the database refused this save because of the named foreign key.</summary>
    public static bool Violates(this DbUpdateException exception, string foreignKey) => exception.InnerException switch
    {
        // Deleting a referenced row is a restrict violation from PostgreSQL 18 on.
        PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation } postgres => postgres.ConstraintName == foreignKey,
        // SQL Server names the constraint only in the message.
        SqlException { Number: 547 } sqlServer => sqlServer.Message.Contains($"\"{foreignKey}\"", StringComparison.Ordinal),
        _ => false,
    };
}
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// Adds a user to the schema of an earlier migration. Plain SQL with the columns of that time, because the current model
/// also writes columns that were added later.
/// </summary>
internal static class OldSchemaUser
{
    public static async Task<int> Add(AppDbContext context, string login, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO "Users" ("Login", "Password", "PricingLevel", "UserRole", "CreationDate", "FailedLoginAttempts", "PreferredCurrencyId")
            VALUES ({login}, {"x"}, {(int)PricingLevel.Free}, {(int)UserRole.User}, {DateTime.UtcNow}, {0}, {DefaultCurrency.PLN.Id})
            """, cancellationToken);
        return await context.Users.Where(x => x.Login == login).Select(x => x.Id).SingleAsync(cancellationToken);
    }
}
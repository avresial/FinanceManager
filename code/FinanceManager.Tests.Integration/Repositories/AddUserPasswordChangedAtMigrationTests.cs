using FinanceManager.Api.Migrations;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Runs the migration on a disposable PostgreSQL and SQL Server that already hold a user, down and up again.</summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class AddUserPasswordChangedAtMigrationTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task ExistingUserIsKept_WithoutAPasswordChange(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), $"Docker is required for the {provider} migration test.");
        var containerName = $"fm-password-changed-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql")
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            await using AppDbContext context = new(builder.Options);

            // The migration history starts with PostgreSQL-only DDL, so SQL Server starts from the current model instead.
            if (context.Database.IsNpgsql()) await context.GetService<IMigrator>().MigrateAsync(nameof(AddUserPasswordChangedAt), ct);
            else await context.Database.EnsureCreatedAsync(ct);
            context.Users.Add(new UserDto
            {
                Login = "migration@example.test",
                Password = "invented",
                CreationDate = DateTime.UtcNow,
                PasswordChangedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync(ct);

            var migration = new AddUserPasswordChangedAt { ActiveProvider = context.Database.ProviderName! };
            foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate([.. migration.DownOperations, .. migration.UpOperations]))
                await context.Database.ExecuteSqlRawAsync(command.CommandText, ct);

            var user = await context.Users.AsNoTracking().SingleAsync(x => x.Login == "migration@example.test", ct);
            Assert.Null(user.PasswordChangedAt);
            Assert.Equal("invented", user.Password);
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }
}
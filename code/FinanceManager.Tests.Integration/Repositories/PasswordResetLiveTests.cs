using FinanceManager.Application.Identity;
using FinanceManager.Application.Identity.RefreshTokens;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Infrastructure;
using FinanceManager.Infrastructure.Features.Identity.Repositories;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// The promises that rest on row locking, on a disposable PostgreSQL or SQL Server database with the production
/// registration. Each race holds the account row until both requests wait for it, so they truly overlap.
/// </summary>
[Trait("Category", "Integration")]
public sealed class PasswordResetLiveTests
{
    private const int _rounds = 5;

    [Theory, InlineData(false), InlineData(true)]
    public async Task SimultaneousRedemptions_OnlyOneSucceeds(bool sqlServer)
    {
        await using var database = await LiveDatabase.Create(sqlServer);
        for (var round = 0; round < _rounds; round++)
        {
            var userId = await database.AddUser();
            Assert.True(await database.Issue(userId, $"link-{round}"));

            var results = await database.Race(userId,
                () => database.Reset($"link-{round}", "first"), () => database.Reset($"link-{round}", "second"));

            Assert.Single(results, true);
            Assert.Equal(results[0] ? "first" : "second", await database.Password(userId));
            Assert.False(await database.Reset($"link-{round}", "third"));
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task NewerLink_EndsOlderOnes_AlsoWhenIssuedTogether(bool sqlServer)
    {
        await using var database = await LiveDatabase.Create(sqlServer);
        var userId = await database.AddUser();
        Assert.True(await database.Issue(userId, "older"));
        Assert.True(await database.Issue(userId, "newer"));
        Assert.False(await database.Reset("older", "older"));
        Assert.True(await database.Reset("newer", "newer"));
        Assert.Equal("newer", await database.Password(userId));

        for (var round = 0; round < _rounds; round++)
        {
            userId = await database.AddUser();
            await database.Race(userId, () => database.Issue(userId, $"left-{round}"), () => database.Issue(userId, $"right-{round}"));
            bool[] redeemed = [await database.Reset($"left-{round}", "left"), await database.Reset($"right-{round}", "right")];
            Assert.Single(redeemed, true);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task AccountLimit_HoldsForSimultaneousRequests(bool sqlServer)
    {
        await using var database = await LiveDatabase.Create(sqlServer);
        var userId = await database.AddUser();

        var results = await database.Race(userId, [.. Enumerable.Range(0, 6)
            .Select(index => (Func<Task<bool>>)(() => database.Issue(userId, $"limit-{index}")))]);

        Assert.Equal(3, results.Count(issued => issued));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task PasswordChangeAndReset_OnlyTheFirstToFinishCounts(bool sqlServer)
    {
        await using var database = await LiveDatabase.Create(sqlServer);
        for (var round = 0; round < _rounds; round++)
        {
            var userId = await database.AddUser();
            await database.Issue(userId, $"change-{round}");
            Func<Task<bool>> reset = () => database.Reset($"change-{round}", "reset");
            Func<Task<bool>> change = () => database.ChangePassword(userId, "original", "changed");

            var resetFirst = round % 2 == 0;
            var results = resetFirst ? await database.Race(userId, reset, change) : await database.Race(userId, change, reset);

            Assert.Single(results, true);
            Assert.Equal(results[0] == resetFirst ? "reset" : "changed", await database.Password(userId));
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task HashUpgradeCannotOverwriteConcurrentPasswordChangeOrReset(bool sqlServer)
    {
        await using var database = await LiveDatabase.Create(sqlServer);
        const string original = "invented-original-password";
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(original)));
        for (var round = 0; round < _rounds; round++)
        {
            var userId = await database.AddUser(legacyHash);
            var upgrade = PasswordHash.Create(original);
            var replacement = PasswordHash.Create("different-password");
            Func<Task<bool>> rehash = () => database.UpgradePassword(userId, legacyHash, upgrade);

            var link = $"upgrade-{round}";
            await database.Issue(userId, link);
            bool VerifyOriginal(string hash) => PasswordHash.Verify(original, hash);
            Func<Task<bool>> replace = round % 2 == 0
                ? () => database.ChangePassword(userId, VerifyOriginal, replacement)
                : () => database.Reset(link, replacement);

            var results = round % 4 < 2
                ? await database.Race(userId, rehash, replace)
                : await database.Race(userId, replace, rehash);

            Assert.True(results[round % 4 < 2 ? 1 : 0]);
            Assert.True(replacement == await database.Password(userId));
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task OverlappingRefreshes_KeepBothTabsSignedIn_UntilTheReset(bool sqlServer)
    {
        await using var database = await LiveDatabase.Create(sqlServer);
        var userId = await database.AddUser();
        var session = await database.Tokens(tokens => tokens.Issue(userId));

        var tabs = await database.Race(userId, () => database.Rotate(session), () => database.Rotate(session));

        var left = Assert.IsType<RefreshTokenRotationResult.Rotated>(tabs[0]).NewRefreshToken;
        var right = Assert.IsType<RefreshTokenRotationResult.Rotated>(tabs[1]).NewRefreshToken;
        left = Assert.IsType<RefreshTokenRotationResult.Rotated>(await database.Rotate(left)).NewRefreshToken;
        right = Assert.IsType<RefreshTokenRotationResult.Rotated>(await database.Rotate(right)).NewRefreshToken;

        var signedOut = await database.Tokens(tokens => tokens.Issue(userId));
        await database.Race(userId, () => database.Rotate(signedOut),
            () => database.Tokens<RefreshTokenRotationResult>(async tokens =>
            {
                // Signing out while another tab refreshes must end the token that refresh is adding too.
                await tokens.Revoke(signedOut);
                return new RefreshTokenRotationResult.Revoked();
            }));
        Assert.Equal(2, await database.Count(context => context.RefreshTokens.CountAsync(x => x.UserId == userId && x.RevokedAt == null)));

        await database.Issue(userId, "ends-sessions");
        // The last refresh read its token as active and waited behind both the other tab's refresh and the reset.
        await database.Race(userId, async () => { await database.Rotate(left); return true; },
            () => database.Reset("ends-sessions", "reset"),
            async () => { await database.Rotate(left); return true; }, async () => { await database.Rotate(right); return true; });
        Assert.Equal(0, await database.Count(context => context.RefreshTokens.CountAsync(x => x.UserId == userId && x.RevokedAt == null)));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task GrantApprovedDuringAResetOrChange_DoesNotSurviveIt(bool sqlServer)
    {
        await using var database = await LiveDatabase.Create(sqlServer);
        for (var round = 0; round < _rounds; round++)
        {
            foreach (var isReset in new[] { true, false })
            {
                var userId = await database.AddUser();
                var signedInAt = DateTime.UtcNow.AddMinutes(-1);
                var link = $"grant-{round}";
                if (isReset) await database.Issue(userId, link);
                Func<Task<bool>> replace = isReset
                    ? () => database.Reset(link, "replaced")
                    : () => database.ChangePassword(userId, "original", "replaced");
                Func<Task<bool>> approve = () => database.Approve(userId, signedInAt);

                var replaceFirst = round % 2 == 0;
                var results = replaceFirst ? await database.Race(userId, replace, approve) : await database.Race(userId, approve, replace);

                Assert.True(results[replaceFirst ? 0 : 1]);
                Assert.Equal(0, await database.Count(context => context.Set<OpenIddictEntityFrameworkCoreAuthorization>()
                    .CountAsync(x => x.Subject == userId.ToString() && x.Status == Statuses.Valid)));
                Assert.True(await database.Approve(userId, DateTime.UtcNow));
            }
        }
    }

    private sealed class LiveDatabase(ServiceProvider services) : IAsyncDisposable
    {
        private int _users;

        public static async Task<LiveDatabase> Create(bool sqlServer)
        {
            var variable = PreContractDatabase.ConnectionVariable(sqlServer);
            var connection = Environment.GetEnvironmentVariable(variable);
            Assert.SkipWhen(string.IsNullOrWhiteSpace(connection), $"Set {variable} to test password resets on a disposable database.");

            var name = $"fm_reset_{Guid.NewGuid():N}";
            var configuration = new ConfigurationManager();
            configuration["ConnectionStrings:FinanceManagerDb"] = sqlServer
                ? new SqlConnectionStringBuilder(connection) { InitialCatalog = name }.ConnectionString
                : new NpgsqlConnectionStringBuilder(connection) { Database = name }.ConnectionString;
            configuration["DatabaseProvider"] = sqlServer ? "SqlServer" : "PostgreSQL";

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDatabase(configuration);
            services.AddSingleton<IDateTimeProvider, SystemClock>();
            services.AddSingleton(Options.Create(new RefreshTokenOptions()));
            services.AddScoped<IUserRepository, UserRepository>();
            services.AddScoped<IPasswordResetTokenRepository, PasswordResetTokenRepository>();
            services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
            services.AddScoped<RefreshTokenService>();
            var database = new LiveDatabase(services.BuildServiceProvider());

            // The migration chain is PostgreSQL-typed, so SQL Server starts from the current model.
            await database.Use<AppDbContext, bool>(async context =>
            {
                if (sqlServer) return await context.Database.EnsureCreatedAsync();
                await context.Database.MigrateAsync();
                return true;
            });
            await database.Use<IOpenIddictApplicationManager, object>(applications => applications.CreateAsync(
                new OpenIddictApplicationDescriptor { ClientId = "live-client", ClientType = ClientTypes.Public }).AsTask());
            return database;
        }

        public async Task<int> AddUser(string hash = "original") => await Use<AppDbContext, int>(async context =>
        {
            var user = new UserDto { Login = $"live-{++_users}@example.test", Password = hash, CreationDate = DateTime.UtcNow };
            context.Users.Add(user);
            await context.SaveChangesAsync();
            return user.Id;
        });

        public Task<bool> Issue(int userId, string hash) => Use<IPasswordResetTokenRepository, bool>(tokens =>
        {
            var now = DateTime.UtcNow;
            return tokens.TryIssue(new PasswordResetToken { UserId = userId, TokenHash = hash, CreatedAt = now, ExpiresAt = now.AddMinutes(30) },
                now.AddHours(-1), 3, CancellationToken.None);
        });

        public Task<bool> Reset(string hash, string password) => Use<IPasswordResetTokenRepository, bool>(tokens =>
            tokens.TryReset(hash, password, DateTime.UtcNow, CancellationToken.None));

        public Task<bool> ChangePassword(int userId, string current, string password) =>
            ChangePassword(userId, hash => hash == current, password);

        public Task<bool> ChangePassword(int userId, Func<string, bool> verifyCurrent, string password) =>
            Use<IPasswordResetTokenRepository, bool>(tokens =>
                tokens.TryChangePassword(userId, verifyCurrent, password, CancellationToken.None));

        public Task<bool> UpgradePassword(int userId, string expected, string replacement) =>
            Use<IUserRepository, bool>(users =>
                users.TryUpgradePasswordHash(userId, expected, replacement, CancellationToken.None));

        public Task<bool> Approve(int userId, DateTime signedInAt) => Use<McpOAuthGrantIssuer, bool>(async grants =>
            await grants.TryCreateAsync(new ClaimsIdentity(), userId, "live-client", ["mcp"], signedInAt, CancellationToken.None) is not null);

        public Task<T> Tokens<T>(Func<RefreshTokenService, Task<T>> use) => Use(use);

        public Task<RefreshTokenRotationResult> Rotate(string token) => Tokens(tokens => tokens.ValidateAndRotate(token));

        public Task<string> Password(int userId) => Use<AppDbContext, string>(context =>
            context.Users.Where(x => x.Id == userId).Select(x => x.Password).SingleAsync());

        public Task<int> Count(Func<AppDbContext, Task<int>> count) => Use(count);

        /// <summary>Starts the requests in the given order while the account row is held, then lets them go.</summary>
        public Task<T[]> Race<T>(int userId, params Func<Task<T>>[] requests) => Use<AppDbContext, T[]>(async context =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.Users.Where(x => x.Id == userId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.FailedLoginAttempts, x => x.FailedLoginAttempts));

            var running = new List<Task<T>>();
            foreach (var request in requests)
            {
                running.Add(Task.Run(request));
                await WaitUntilBlocked(running.Count);
            }

            await transaction.CommitAsync();
            return await Task.WhenAll(running);
        });

        // Counts the database's own list of waiting requests, so a slow machine cannot let one arrive late. It needs its
        // own connection: PostgreSQL shows an unchanging list for as long as a transaction lasts.
        private Task<bool> WaitUntilBlocked(int requests) => Use<AppDbContext, bool>(async context =>
        {
            var waiting = context.Database.IsSqlServer()
                ? "SELECT COUNT(*) AS Value FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND database_id = DB_ID()"
                : "SELECT COUNT(*)::int AS \"Value\" FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()";
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (await context.Database.SqlQueryRaw<int>(waiting).SingleAsync() < requests)
            {
                Assert.True(DateTime.UtcNow < deadline, $"Only some of {requests} requests reached the account lock.");
                await Task.Delay(20);
            }

            return true;
        });

        private async Task<TResult> Use<TService, TResult>(Func<TService, Task<TResult>> use) where TService : notnull
        {
            await using var scope = services.CreateAsyncScope();
            return await use(scope.ServiceProvider.GetRequiredService<TService>());
        }

        public async ValueTask DisposeAsync()
        {
            await Use<AppDbContext, bool>(context => context.Database.EnsureDeletedAsync());
            await services.DisposeAsync();
        }

        private sealed class SystemClock : IDateTimeProvider
        {
            public DateTime UtcNow => DateTime.UtcNow;
        }
    }
}
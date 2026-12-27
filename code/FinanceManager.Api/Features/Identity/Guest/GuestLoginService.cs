using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Identity.Seeders;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;

namespace FinanceManager.Api.Features.Identity.Guest;

public class GuestLoginService(IGuestSessionStore guestSessionStore, GuestPreparationGate preparationGate,
    GuestSessionReleaser releaser, GuestRefusalRecorder refusals, IServiceScopeFactory scopeFactory,
    JwtTokenGenerator jwtTokenGenerator, TimeProvider timeProvider, ILogger<GuestLoginService> logger) : IGuestLoginService
{
    public const string GuestLogin = "guest";

    // Far above a normal seed, so only a stuck one gives its places back this way.
    private static readonly TimeSpan _preparationTimeout = TimeSpan.FromMinutes(2);

    public async Task<GuestLoginResult> LoginAsGuest(CancellationToken cancellationToken = default, string? clientAddress = null)
    {
        var reservation = guestSessionStore.TryReserve(clientAddress);
        if (reservation.Refusal == GuestRefusalReason.Full)
        {
            // The sweep runs only every few minutes; expired sessions must not keep visitors out until then.
            releaser.ReleaseExpired();
            reservation = guestSessionStore.TryReserve(clientAddress);
        }

        if (reservation.GuestUserId is not int guestUserId)
            return Refuse(reservation);

        var prepared = false;
        try
        {
            if (!await preparationGate.TryEnter(cancellationToken))
                return Refuse(new(null, GuestRefusalReason.Busy, GuestSessionStore.BusyRetryAfter));

            try
            {
                using var timeout = new CancellationTokenSource(_preparationTimeout, timeProvider);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                await SeedGuestSandbox(guestUserId, linked.Token);
                linked.Token.ThrowIfCancellationRequested();
            }
            finally
            {
                preparationGate.Exit();
            }

            var token = jwtTokenGenerator.GenerateToken(GuestLogin, guestUserId, UserRole.User, isGuest: true);
            guestSessionStore.Activate(guestUserId);
            prepared = true;
            return new(token);
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Guest sandbox seeding cancelled for {GuestUserId}; aborting guest login.", guestUserId);
            if (cancellationToken.IsCancellationRequested) throw;
            return new(null);
        }
        catch (Exception ex)
        {
            // A half-seeded sandbox would land the guest in a broken-looking app, so surface a hard failure.
            logger.LogError(ex, "Failed to seed guest sandbox for {GuestUserId}; aborting guest login.", guestUserId);
            return new(null);
        }
        finally
        {
            // Runs after the seeding scope is disposed, so nothing writes to the database that is dropped here.
            if (!prepared)
                releaser.Release(guestUserId);
        }
    }

    private GuestLoginResult Refuse(GuestReservation reservation)
    {
        refusals.Record(reservation.Refusal!.Value);
        return new(null, reservation);
    }

    // Seeding runs before the request principal carries an isGuest claim, so we open a fresh scope and pin the
    // ambient guest accessor to route AppDbContext to the per-session in-memory database.
    private async Task SeedGuestSandbox(int guestUserId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IGuestSessionAccessor>().SetGuestUserId(guestUserId);
        var seeder = scope.ServiceProvider.GetRequiredService<GuestAccountSeeder>();
        await seeder.SeedForGuest(guestUserId, cancellationToken);
    }
}
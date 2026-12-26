using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>Drops a session's in-memory database and only then gives its place back.</summary>
public sealed class GuestSessionReleaser(
    IGuestSessionStore sessionStore,
    InMemoryDatabaseRoot inMemoryDatabaseRoot,
    ILogger<GuestSessionReleaser> logger)
{
    private readonly Lock _expiredLock = new();

    public void Release(int guestUserId)
    {
        try
        {
            DropGuestDatabase(guestUserId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to drop in-memory database for guest {GuestUserId}", guestUserId);
        }
        finally
        {
            sessionStore.Remove(guestUserId);
        }
    }

    public int ReleaseExpired()
    {
        // Callers arriving during a release wait for it, so they see the places it frees.
        lock (_expiredLock)
        {
            var expired = sessionStore.GetExpired();
            foreach (var guestUserId in expired)
                Release(guestUserId);

            if (expired.Count > 0)
                logger.LogInformation("Cleared {Count} expired guest session(s).", expired.Count);

            return expired.Count;
        }
    }

    // The shared InMemoryDatabaseRoot is required: by default EF Core's InMemory provider keeps a separate store
    // per internal service provider, so a standalone DbContext built here would otherwise target a different
    // store than the DI-resolved contexts and silently fail to clear anything.
    private void DropGuestDatabase(int guestUserId)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(GuestDatabaseNaming.DatabaseNameFor(guestUserId), inMemoryDatabaseRoot);

        using var context = new AppDbContext(optionsBuilder.Options);
        context.Database.EnsureDeleted();
    }
}
namespace FinanceManager.Api.Features.Identity.Guest;

public interface IGuestSessionStore
{
    /// <summary>Atomically takes a place for a session that is about to be prepared.</summary>
    GuestReservation TryReserve(string? clientAddress = null);

    /// <summary>Marks a reserved session as prepared, so that its token is accepted.</summary>
    void Activate(int guestUserId);

    /// <summary>
    /// Keeps a live session's data from being dropped until the result is disposed, or returns <c>null</c> when the
    /// session is unknown, still being prepared or expired.
    /// </summary>
    IDisposable? TryUse(int guestUserId);

    /// <summary>Prepared sessions past their lifetime that nothing is using.</summary>
    IReadOnlyCollection<int> GetExpired();

    /// <summary>Gives the session's place back. Returns <c>false</c> when it was already given back.</summary>
    bool Remove(int guestUserId);

    void ExpireForCleanup(int guestUserId);
}
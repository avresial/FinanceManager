using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Shared.Diagnostics;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;

namespace FinanceManager.Api.Features.Identity.Guest;

public sealed class GuestSessionStore(IOptions<GuestSessionOptions> options, IOptions<JwtAuthOptions> jwtOptions,
    TimeProvider timeProvider) : IGuestSessionStore
{
    public static readonly TimeSpan BusyRetryAfter = TimeSpan.FromSeconds(10);

    // A guest cannot refresh its token, so the session is worth keeping exactly as long as the token is accepted.
    private readonly TimeSpan _lifetime =
        TimeSpan.FromMinutes(jwtOptions.Value.TokenValidityMins) + ApiSecurityExtensions.TokenClockSkew;
    private readonly Lock _lock = new();
    private readonly Dictionary<int, Session> _sessions = [];
    // A random start, so a token issued before a restart does not name a session of the new run.
    private int _nextGuestId = -RandomNumberGenerator.GetInt32(1 << 30);
    private int _preparing;

    public GuestReservation TryReserve()
    {
        var limits = options.Value;
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            if (_sessions.Count >= limits.MaxActiveSessions)
            {
                var untilExpiry = _sessions.Values.Min(x => x.ExpiresAt) - now;
                // Already expired but not yet dropped means a request still uses it, so a place frees up shortly.
                return new(null, GuestRefusalReason.Full, untilExpiry > TimeSpan.Zero ? untilExpiry : BusyRetryAfter);
            }

            if (_preparing >= limits.MaxConcurrentPreparations + limits.MaxWaitingPreparations)
                return new(null, GuestRefusalReason.Busy, BusyRetryAfter);

            // Negative ids keep guest sandbox keys separate from real user ids (which are positive identity columns).
            var guestUserId = --_nextGuestId;
            _sessions[guestUserId] = new Session(now + _lifetime);
            _preparing++;
            FinanceManagerTelemetry.GuestSessionsActive.Add(1);
            FinanceManagerTelemetry.GuestSessionsPreparing.Add(1);
            return new(guestUserId);
        }
    }

    public void Activate(int guestUserId)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(guestUserId, out var session))
                return;

            // The token is issued after preparation, so the lifetime counts from here rather than from the reservation.
            session.ExpiresAt = timeProvider.GetUtcNow() + _lifetime;
            FinishPreparing(session);
        }
    }

    public IDisposable? TryUse(int guestUserId)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(guestUserId, out var session) || session.IsPreparing ||
                session.ExpiresAt <= timeProvider.GetUtcNow())
                return null;

            session.Users++;
            return new GuestSessionUse(() =>
            {
                lock (_lock) session.Users--;
            });
        }
    }

    public IReadOnlyCollection<int> GetExpired()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            return [.. _sessions.Where(x => !x.Value.IsPreparing && x.Value.Users == 0 && x.Value.ExpiresAt <= now).Select(x => x.Key)];
        }
    }

    public bool Remove(int guestUserId)
    {
        lock (_lock)
        {
            if (!_sessions.Remove(guestUserId, out var session))
                return false;

            FinishPreparing(session);
            FinanceManagerTelemetry.GuestSessionsActive.Add(-1);
            return true;
        }
    }

    private void FinishPreparing(Session session)
    {
        if (!session.IsPreparing) return;

        session.IsPreparing = false;
        _preparing--;
        FinanceManagerTelemetry.GuestSessionsPreparing.Add(-1);
    }

    private sealed class Session(DateTimeOffset expiresAt)
    {
        public DateTimeOffset ExpiresAt { get; set; } = expiresAt;
        public bool IsPreparing { get; set; } = true;
        public int Users { get; set; }
    }
}
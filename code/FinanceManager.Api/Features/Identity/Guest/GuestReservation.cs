namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>A place for one demo session, or the reason there is none and when to try again.</summary>
public sealed record GuestReservation(int? GuestUserId, GuestRefusalReason? Refusal = null, TimeSpan RetryAfter = default);
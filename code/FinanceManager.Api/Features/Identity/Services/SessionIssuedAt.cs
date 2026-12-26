using System.Globalization;
using System.Security.Claims;

namespace FinanceManager.Api.Features.Identity.Services;

/// <summary>
/// The moment a session was issued, in milliseconds. The standard <c>iat</c> claim and cookie times hold whole seconds,
/// which cannot tell a session from just before a password change from the one that follows it in the same second.
/// </summary>
public static class SessionIssuedAt
{
    public const string ClaimType = "issued_at_ms";

    public static Claim ToClaim(DateTime issuedAtUtc) =>
        new(ClaimType, new DateTimeOffset(issuedAtUtc).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

    /// <summary>Returns <c>null</c> for a session without the claim, so callers must refuse it.</summary>
    public static DateTime? Read(ClaimsPrincipal? session) =>
        long.TryParse(session?.FindFirstValue(ClaimType), NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime
            : null;
}
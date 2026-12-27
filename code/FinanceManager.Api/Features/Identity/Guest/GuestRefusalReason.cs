namespace FinanceManager.Api.Features.Identity.Guest;

public enum GuestRefusalReason
{
    /// <summary>All session places are taken.</summary>
    Full,

    /// <summary>Too many sessions are being prepared right now.</summary>
    Busy,
}
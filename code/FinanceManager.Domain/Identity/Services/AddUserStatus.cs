namespace FinanceManager.Domain.Identity.Services;

public enum AddUserStatus
{
    Created,
    RateLimited,
    /// <summary>The server refused the email or the password and said why.</summary>
    Refused,
    Failed,
}
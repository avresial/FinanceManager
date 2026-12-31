namespace FinanceManager.Domain.Identity.Services;

/// <summary>Outcome of creating an account.</summary>
public sealed record AddUserResult
{
    // No public primary constructor: the factories keep each payload with its status.
    private AddUserResult(AddUserStatus status) => Status = status;

    public AddUserStatus Status { get; }

    /// <summary>Set only for <see cref="AddUserStatus.RateLimited"/>; zero when the server did not say.</summary>
    public TimeSpan? RetryAfter { get; private init; }

    /// <summary>The server's reason. Set only for <see cref="AddUserStatus.Refused"/>.</summary>
    public string? EmailError { get; private init; }

    /// <inheritdoc cref="EmailError"/>
    public string? PasswordError { get; private init; }

    public static AddUserResult Created() => new(AddUserStatus.Created);
    public static AddUserResult RateLimited(TimeSpan retryAfter) => new(AddUserStatus.RateLimited) { RetryAfter = retryAfter };
    public static AddUserResult Refused(string? emailError, string? passwordError) =>
        new(AddUserStatus.Refused) { EmailError = emailError, PasswordError = passwordError };
    public static AddUserResult Failed() => new(AddUserStatus.Failed);
}
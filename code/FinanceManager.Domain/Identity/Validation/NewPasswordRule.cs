namespace FinanceManager.Domain.Identity.Validation;

/// <summary>
/// The rule for every new password. Signing in and typing the current password do not use it, so passwords set
/// before it keep working.
/// </summary>
public static class NewPasswordRule
{
    public const int MinimumLength = 12;
    public const int MaximumLength = 128;
    public const string Hint = "At least 12 characters";
    public const string Error = "Use 12 to 128 characters";

    public static bool IsMet(string password) => password.Length is >= MinimumLength and <= MaximumLength;
}
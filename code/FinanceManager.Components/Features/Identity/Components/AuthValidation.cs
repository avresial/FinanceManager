using FinanceManager.Domain.Identity.Validation;
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Components.Features.Identity.Components;

/// <summary>Messages for the sign-in, registration and password forms. The API limits stay in charge.</summary>
internal static class AuthValidation
{
    public static string? Required(string value, string message) => string.IsNullOrWhiteSpace(value) ? message : null;

    public static string? Email(string value) => Required(value, "Enter your email")
        ?? (new EmailAddressAttribute().IsValid(value) ? null : "Invalid email address");

    public static string? NewPassword(string value) =>
        NewPasswordRule.IsMet(value) ? null : NewPasswordRule.Error;

    public static string? Confirmation(string value, string password) => Required(value, "Repeat the password")
        ?? (value == password ? null : "Passwords don't match");

    /// <summary>Keeps only the fields that have a message.</summary>
    public static Dictionary<string, string> Collect(params (string Field, string? Error)[] results) =>
        results.Where(result => result.Error is not null).ToDictionary(result => result.Field, result => result.Error!);
}
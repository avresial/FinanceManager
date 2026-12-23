using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Components.Features.Administration.Services;

/// <summary>The rules of the admin user list: who is in it, in which order, and what a row says.</summary>
public static class AdminUserList
{
    // The same point as in the user's own settings.
    private const int _nearLimitPercentage = 80;

    public static int UsedPercentage(UserDetails user) =>
        user.RecordCapacity.TotalCapacity > 0 ? (int)(user.RecordCapacity.UsedCapacity * 100L / user.RecordCapacity.TotalCapacity) : 0;

    public static bool IsNearLimit(UserDetails user) => UsedPercentage(user) >= _nearLimitPercentage;

    public static bool IsIn(UserDetails user, UserListFilter filter) => filter switch
    {
        UserListFilter.NearLimit => IsNearLimit(user),
        UserListFilter.NeverSignedIn => user.LastLoggedAt is null,
        _ => true,
    };

    /// <summary>The newest sign-in first; near the limit the fullest first.</summary>
    public static List<UserDetails> Select(IEnumerable<UserDetails> users, string search, UserListFilter filter)
    {
        var text = search.Trim();
        var found = users.Where(user => IsIn(user, filter)
            && (user.Login.Contains(text, StringComparison.OrdinalIgnoreCase) || user.UserId.ToString() == text));

        return
        [
            .. (filter == UserListFilter.NearLimit
                ? found.OrderByDescending(user => user.RecordCapacity.GetStorageUsedPercentage())
                : found.OrderByDescending(user => user.LastLoggedAt ?? DateTime.MinValue))
            .ThenBy(user => user.UserId)
        ];
    }

    /// <summary>The day of the last sign-in. It is stored as a UTC day, without a time.</summary>
    public static string LastSignIn(DateTime? day, DateTime utcNow) => day is not DateTime signedIn ? "Never signed in"
        : (utcNow.Date - signedIn.Date).Days switch
        {
            <= 0 => "Today",
            1 => "Yesterday",
            <= 30 and var days => $"{days} days ago",
            _ => DateFormatter.Format(signedIn),
        };

    /// <summary>The same as a sentence, for where no heading says what the day is.</summary>
    public static string LastSignInSentence(DateTime? day, DateTime utcNow)
    {
        var text = LastSignIn(day, utcNow);
        if (day is not DateTime signedIn) return text;
        return (utcNow.Date - signedIn.Date).Days switch
        {
            <= 1 => $"Signed in {text.ToLowerInvariant()}",
            <= 30 => $"Signed in {text}",
            _ => $"Signed in on {text}",
        };
    }
}
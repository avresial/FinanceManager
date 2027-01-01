namespace FinanceManager.Components.Shared.Layout;

/// <summary>A page the navigation can open. The menu and the bottom bar share these, so a page has the same name and icon in both.</summary>
/// <param name="Icon">The outlined icon.</param>
/// <param name="CurrentIcon">Its filled form, shown while the page is open; a few icons look the same in both.</param>
public sealed record NavDestination(string Title, string Icon, string CurrentIcon, string Href, string TestId)
{
    /// <summary>Takes its place without being shown, because it is not known yet whether this user has the link.</summary>
    public bool IsPending { get; init; }

    /// <summary>Whether <paramref name="relativePath"/>, relative to the base address, is this page or one below it.</summary>
    public bool Matches(string relativePath) => IsAtOrBelow(relativePath, Href);

    private static bool IsAtOrBelow(string relativePath, string href)
    {
        var path = relativePath.Split('?', '#')[0].Trim('/');
        return path.Equals(href, StringComparison.OrdinalIgnoreCase)
            || (href.Length > 0 && path.StartsWith($"{href}/", StringComparison.OrdinalIgnoreCase));
    }
}
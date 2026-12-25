namespace FinanceManager.Components.Shared.Layout;

/// <summary>A page the navigation can open. The menu and the bottom bar share these, so a page has the same name and icon in both.</summary>
/// <param name="EditPages">Pages with an address of their own that belong to this one, such as adding or editing an item of its list.</param>
public sealed record NavDestination(string Title, string Icon, string Href, string TestId, params string[] EditPages)
{
    /// <summary>Whether <paramref name="relativePath"/>, relative to the base address, is this page, one below it or one of its edit pages.</summary>
    public bool Matches(string relativePath) => IsAtOrBelow(relativePath, Href) || IsEditPage(relativePath);

    public bool IsEditPage(string relativePath) => EditPages.Any(page => IsAtOrBelow(relativePath, page));

    private static bool IsAtOrBelow(string relativePath, string href)
    {
        var path = relativePath.Split('?', '#')[0].Trim('/');
        return path.Equals(href, StringComparison.OrdinalIgnoreCase)
            || (href.Length > 0 && path.StartsWith($"{href}/", StringComparison.OrdinalIgnoreCase));
    }
}
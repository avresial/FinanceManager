namespace FinanceManager.Components.Shared.Layout;

/// <summary>A page the navigation can open. The menu and the bottom bar share these, so a page has the same name and icon in both.</summary>
public sealed record NavDestination(string Title, string Icon, string Href, string TestId)
{
    /// <summary>Whether <paramref name="relativePath"/>, relative to the base address, is this page or one below it.</summary>
    public bool Matches(string relativePath)
    {
        var path = relativePath.Split('?', '#')[0].Trim('/');
        return path.Equals(Href, StringComparison.OrdinalIgnoreCase)
            || (Href.Length > 0 && path.StartsWith($"{Href}/", StringComparison.OrdinalIgnoreCase));
    }
}
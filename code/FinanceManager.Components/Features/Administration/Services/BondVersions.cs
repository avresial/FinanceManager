namespace FinanceManager.Components.Features.Administration.Services;

/// <summary>
/// The version a change to a bond has to name. A deleted rate reaches the server only when Undo is over, which gives the bond a
/// new version after the user has already started the next change. That one is still based on what the user saw, so it names
/// the new version. A change made by anybody else is not known here, so it is still refused.
/// </summary>
public sealed class BondVersions
{
    private readonly Dictionary<string, string> _next = [];

    // This always ends: a deleted rate never comes back with the same id, so a version never does either.
    public string Current(string version)
    {
        while (_next.TryGetValue(version, out var next)) version = next;
        return version;
    }

    /// <summary>A held delete turned one version into the next.</summary>
    public void Note(string version, string next)
    {
        if (version != next) _next[version] = next;
    }
}
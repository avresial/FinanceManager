using System.Text;

namespace FinanceManager.Components.Features.Labels.Models;

/// <summary>
/// Finds the bundled logo of a well-known service from the name on the bank statement, and the initial and colour that
/// stand in for a logo everywhere else.
/// </summary>
/// <remarks>
/// The files in <c>wwwroot/merchant-logos</c> are built from Simple Icons 13.21.0 (CC0 1.0). The marks belong to their
/// owners and only identify the service being paid. Nothing is fetched from another site, so no merchant name leaves the app.
/// </remarks>
public static class MerchantLogoCatalog
{
    public const int ToneCount = 6;

    // Whole words of the statement text, checked top to bottom: a product comes before its company ("google youtube").
    private static readonly (string Words, string File)[] _logos =
    [
        ("netflix", "netflix"),
        ("spotify", "spotify"),
        ("youtube", "youtube"),
        ("youtubepremium", "youtube"),
        ("icloud", "icloud"),
        ("apple music", "applemusic"),
        ("apple tv", "appletv"),
        ("google drive", "googledrive"),
        ("google one", "googledrive"),
        ("google play", "googleplay"),
        ("github", "github"),
        ("dropbox", "dropbox"),
        ("notion", "notion"),
        ("figma", "figma"),
        ("hbo", "hbo"),
        ("hbomax", "hbo"),
        ("prime video", "primevideo"),
        ("amazon prime", "amazonprime"),
        ("openai", "openai"),
        ("chatgpt", "openai"),
        ("claude", "claude"),
        ("anthropic", "claude"),
        ("adobe", "adobe"),
        ("canva", "canva"),
        ("playstation", "playstation"),
        ("nintendo", "nintendo"),
        ("steam", "steam"),
        ("steamgames", "steam"),
        ("twitch", "twitch"),
        ("discord", "discord"),
        ("duolingo", "duolingo"),
        ("audible", "audible"),
        ("tidal", "tidal"),
        ("soundcloud", "soundcloud"),
        ("crunchyroll", "crunchyroll"),
        ("patreon", "patreon"),
        ("linkedin", "linkedin"),
        ("zoom", "zoom"),
        ("slack", "slack"),
        ("nordvpn", "nordvpn"),
        ("proton", "proton"),
        ("protonmail", "proton"),
        ("1password", "1password"),
        ("bitwarden", "bitwarden"),
        ("strava", "strava"),
        ("jetbrains", "jetbrains"),
        ("cloudflare", "cloudflare"),
        ("digitalocean", "digitalocean"),
        ("hetzner", "hetzner"),
        ("allegro", "allegro"),
        ("t mobile", "tmobile"),
        ("orange polska", "orange"),
        ("vodafone", "vodafone"),
        ("todoist", "todoist"),
        ("evernote", "evernote"),
        ("viaplay", "viaplay"),
        ("headspace", "headspace"),
        ("apple", "apple"),
        ("google", "google"),
        ("amazon", "amazon"),
    ];

    /// <summary>Every entry, for the test that checks its file is bundled.</summary>
    internal static IReadOnlyList<(string Words, string File)> Entries => _logos;

    /// <summary>Path of the logo for <paramref name="merchant"/>, relative to the app's base address; null when there is none.</summary>
    public static string? FindLogo(string merchant)
    {
        var text = $" {ToWords(merchant)} ";
        foreach (var (words, file) in _logos)
            if (text.Contains($" {words} ", StringComparison.Ordinal))
                return $"_content/FinanceManager.Components/merchant-logos/{file}.svg";

        return null;
    }

    public static string Initial(string merchant) =>
        merchant.EnumerateRunes().Where(Rune.IsLetterOrDigit).Select(rune => Rune.ToUpperInvariant(rune).ToString()).FirstOrDefault() ?? "?";

    /// <summary>
    /// A colour index below <see cref="ToneCount"/>. Hashed by hand because <see cref="string.GetHashCode()"/> differs on
    /// every start, and a merchant must keep its colour.
    /// </summary>
    public static int Tone(string merchant) =>
        (int)(ToWords(merchant).Aggregate(2166136261u, (hash, character) => unchecked((hash ^ character) * 16777619u)) % ToneCount);

    private static string ToWords(string merchant)
    {
        var words = new StringBuilder(merchant.Length);
        foreach (var character in merchant)
        {
            if (char.IsLetterOrDigit(character))
                words.Append(char.ToLowerInvariant(character));
            else if (words.Length > 0 && words[^1] != ' ')
                words.Append(' ');
        }

        return words.ToString().TrimEnd();
    }
}
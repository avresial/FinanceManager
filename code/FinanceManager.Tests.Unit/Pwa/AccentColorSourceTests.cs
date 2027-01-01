using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceManager.Tests.Unit.Pwa;

/// <summary>
/// Ambers, oranges and reds come from the palette or --fm-primary-text, so near-duplicates cannot pile up again. #1663
/// </summary>
[Trait("Category", "Unit")]
public class AccentColorSourceTests
{
    private static readonly string _code = FindCodeDirectory();

    // The file that defines the shared amber text, the page that loads no theme, and colours that carry data or a brand.
    private static readonly string[] _mayWriteOwnColours =
    [
        "app.css",
        "mcp-consent.css",
        "DiversificationProxyCard.razor.css",
        "ForecastTimelineView.razor.css",
        "MerchantLogo.razor.css",
        "MonthBars.razor.css",
    ];

    [Fact]
    public void Stylesheets_TakeAmbersAndRedsFromTheTheme()
    {
        var stylesheets = new[] { "FinanceManager", "FinanceManager.Components", "FinanceManager.Api" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(_code, project), "*.css", SearchOption.AllDirectories))
            .Where(path => !Regex.IsMatch(path, @"[\\/](bin|obj|bootstrap)[\\/]"))
            .ToList();
        Assert.NotEmpty(stylesheets);

        var ownColours = stylesheets
            .Where(path => !_mayWriteOwnColours.Contains(Path.GetFileName(path)))
            .SelectMany(path => Regex.Matches(WithoutComments(path), @"#(?:[0-9a-f]{6}|[0-9a-f]{3})(?:[0-9a-f]{2}|[0-9a-f])?\b", RegexOptions.IgnoreCase)
                .Where(match => IsAmberOrRed(match.Value))
                .Select(match => $"{Path.GetFileName(path)}: {match.Value}"));

        Assert.Empty(ownColours);
    }

    [Theory]
    [InlineData("#ffb528", true)]
    [InlineData("#855300", true)]
    [InlineData("#ac2922", true)]
    [InlineData("#ffa39b", true)]
    [InlineData("#f80", true)]
    [InlineData("#333", false)]
    [InlineData("#2e7d32", false)]
    [InlineData("#1b6ec2", false)]
    public void IsAmberOrRed_TellsThemFromOtherColours(string colour, bool expected) =>
        Assert.Equal(expected, IsAmberOrRed(colour));

    // Comments name issues, which read like short colours.
    private static string WithoutComments(string path) =>
        Regex.Replace(File.ReadAllText(path), @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static bool IsAmberOrRed(string colour)
    {
        var digits = colour.Length < 7 ? string.Concat(colour[1..4].Select(digit => $"{digit}{digit}")) : colour[1..7];
        var red = int.Parse(digits[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var green = int.Parse(digits[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var blue = int.Parse(digits[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        // Red leads clearly; green between blue and red gives the hues from red to yellow.
        return red - Math.Min(green, blue) > 60 && red > green && green >= blue - 20;
    }

    private static string FindCodeDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "FinanceManager", "App.razor"))) return directory.FullName;

        throw new DirectoryNotFoundException($"Could not find App.razor above {AppContext.BaseDirectory}.");
    }
}
using System.Text.RegularExpressions;

namespace FinanceManager.Tests.Unit.Pwa;

/// <summary>
/// The page colour is written in the palette and again in index.html, which paints before the app starts
/// and tints the browser bar.
/// </summary>
[Trait("Category", "Unit")]
public class BackgroundColorSourceTests
{
    private static readonly string _webUi = FindWebUiDirectory();

    [Theory]
    [InlineData("PaletteLight", 0)]
    [InlineData("PaletteDark", 1)]
    public void PageBarsMenuBootScreenAndBrowserBar_ShareOneColour(string palette, int bootScreenTheme)
    {
        var page = PaletteValue(palette, "Background");

        Assert.Equal(page, PaletteValue(palette, "AppbarBackground"));
        Assert.Equal(page, PaletteValue(palette, "DrawerBackground"));

        var index = File.ReadAllText(Path.Combine(_webUi, "wwwroot", "index.html"));
        var scheme = bootScreenTheme == 0 ? "light" : "dark";
        Assert.Contains($@"<meta name=""theme-color"" media=""(prefers-color-scheme: {scheme})"" content=""{page}"" />", index);

        var bootScreen = Regex.Matches(index, @"--app-bg:\s*([^;]+);");
        Assert.Equal(2, bootScreen.Count);
        Assert.Equal(page, bootScreen[bootScreenTheme].Groups[1].Value);
    }

    private static string PaletteValue(string palette, string name)
    {
        var app = File.ReadAllText(Path.Combine(_webUi, "App.razor"));
        var block = Regex.Match(app, $@"new {palette}\(\)\s*\{{(.*?)\}},", RegexOptions.Singleline);
        var value = Regex.Match(block.Groups[1].Value, $@"\b{name} = ""([^""]+)""");
        Assert.True(value.Success, $"{palette} must set {name}.");
        return value.Groups[1].Value;
    }

    private static string FindWebUiDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "FinanceManager");
            if (File.Exists(Path.Combine(candidate, "App.razor"))) return candidate;
        }

        throw new DirectoryNotFoundException($"Could not find App.razor above {AppContext.BaseDirectory}.");
    }
}
using FinanceManager.Components.Features.Labels.Models;

namespace FinanceManager.Tests.Unit.Components.Features.Labels.Models;

[Trait("Category", "Unit")]
public class MerchantLogoCatalogTests
{
    [Theory]
    [InlineData("Netflix", "netflix")]
    [InlineData("NETFLIX.COM  AMSTERDAM NL", "netflix")]
    [InlineData("GOOGLE *YouTube Premium", "youtube")]
    [InlineData("Google One storage", "googledrive")]
    [InlineData("APPLE.COM/BILL", "apple")]
    [InlineData("T-Mobile Polska S.A.", "tmobile")]
    [InlineData("1PASSWORD", "1password")]
    public void FindLogo_MatchesStatementText(string merchant, string file) =>
        Assert.Equal($"_content/FinanceManager.Components/merchant-logos/{file}.svg", MerchantLogoCatalog.FindLogo(merchant));

    [Theory]
    [InlineData("Rent payment")]
    [InlineData("Pineapple market")]
    [InlineData("Steamboat rental")]
    [InlineData("Orange juice bar")]
    [InlineData("")]
    public void FindLogo_IgnoresPartsOfOtherWords(string merchant) => Assert.Null(MerchantLogoCatalog.FindLogo(merchant));

    [Theory]
    [InlineData("rent payment", "R")]
    [InlineData("  — Żabka", "Ż")]
    [InlineData("4F Club", "4")]
    [InlineData("***", "?")]
    public void Initial_IsTheFirstLetterOrDigit(string merchant, string expected) => Assert.Equal(expected, MerchantLogoCatalog.Initial(merchant));

    [Fact]
    public void Tone_IgnoresCaseAndPunctuationAndStaysInRange()
    {
        Assert.Equal(MerchantLogoCatalog.Tone("Rent payment"), MerchantLogoCatalog.Tone("RENT  PAYMENT."));
        Assert.All(["Rent", "Veg box", "Loan", "Żabka", ""], name => Assert.InRange(MerchantLogoCatalog.Tone(name), 0, MerchantLogoCatalog.ToneCount - 1));
    }

    [Fact]
    public void EveryCatalogEntry_FindsItsOwnBundledFile()
    {
        var folder = FindLogoFolder();
        Assert.All(MerchantLogoCatalog.Entries, entry =>
        {
            Assert.Equal($"_content/FinanceManager.Components/merchant-logos/{entry.File}.svg", MerchantLogoCatalog.FindLogo(entry.Words));
            Assert.True(File.Exists(Path.Combine(folder, $"{entry.File}.svg")), $"Missing {entry.File}.svg");
        });

        var unused = Directory.EnumerateFiles(folder, "*.svg").Select(Path.GetFileNameWithoutExtension).Except(MerchantLogoCatalog.Entries.Select(x => x.File));
        Assert.Empty(unused);
    }

    private static string FindLogoFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "code", "FinanceManager.Components", "wwwroot", "merchant-logos");
            if (Directory.Exists(candidate)) return candidate;
        }

        throw new DirectoryNotFoundException("Could not find the merchant-logos folder above the test output directory.");
    }
}
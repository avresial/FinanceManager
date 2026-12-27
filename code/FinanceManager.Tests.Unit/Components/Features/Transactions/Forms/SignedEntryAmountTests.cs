using FinanceManager.Components.Features.Transactions.Shared.Models;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Forms;

[Trait("Category", "Unit")]
public class SignedEntryAmountTests
{
    [Theory]
    [InlineData("-12,50", "12,50", true, "-12.50")]
    [InlineData("−12.50", "12.50", true, "-12.50")]
    [InlineData("+12.50", "12.50", false, "12.50")]
    [InlineData("1,234.50", "1,234.50", false, "1234.50")]
    [InlineData("1.234,50", "1.234,50", false, "1234.50")]
    [InlineData("1\u202f234,50", "1\u202f234,50", false, "1234.50")]
    [InlineData("1,234,567", "1,234,567", false, "1234567")]
    [InlineData("9999999999999999.99", "9999999999999999.99", false, "9999999999999999.99")]
    [InlineData("-0", "0", true, "0")]
    public void ReadsAFormattedMagnitudeAndOptionalDirection(string input, string text, bool outgoing, string expected)
    {
        var draft = new SignedEntryAmount();
        draft.SetText(input);

        Assert.Equal(text, draft.Text);
        Assert.Equal(outgoing, draft.Outgoing);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), draft.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12.345")]
    [InlineData("1,23,456")]
    [InlineData("1e4")]
    [InlineData("10000000000000000")]
    [InlineData("--12")]
    public void KeepsUnusableTextButProducesNoAmount(string input)
    {
        var draft = new SignedEntryAmount();
        draft.SetText(input);
        Assert.Null(draft.Value);
    }

    [Fact]
    public void SwitchingDirectionKeepsTheDraftText()
    {
        var draft = new SignedEntryAmount { Value = -25.90m };
        Assert.True(draft.Outgoing);
        Assert.DoesNotContain("-", draft.Text);

        draft.SetText("25,90");
        draft.Outgoing = false;

        Assert.Equal("25,90", draft.Text);
        Assert.Equal(25.90m, draft.Value);
    }
}
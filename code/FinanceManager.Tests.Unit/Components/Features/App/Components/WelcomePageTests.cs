using Bunit;
using FinanceManager.Components.Features.App.Components;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.App.Components;

[Trait("Category", "Unit")]
public sealed class WelcomePageTests : BunitContext
{
    public WelcomePageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
    }

    [Theory]
    [InlineData("cash", "cash")]
    [InlineData("bond", "bonds")]
    [InlineData("investment", "investments")]
    public void EachKind_CanBeAddedOrImportedFromItsRow(string kind, string name)
    {
        var page = Render<WelcomePage>();

        var add = page.Find($"[data-testid=welcome-add-{kind}]");
        var import = page.Find($"[data-testid=welcome-import-{kind}]");

        Assert.Equal($"Transactions?dialog=add-entry&kind={kind}", add.GetAttribute("href"));
        Assert.Equal($"Transactions/Import/{kind}", import.GetAttribute("href"));
        // On a phone the links show only an icon, so the label has to name them.
        Assert.Equal($"Add {name}", add.GetAttribute("aria-label"));
        Assert.Equal($"Import {name} from a file", import.GetAttribute("aria-label"));
        Assert.Same(add.ParentElement, import.ParentElement);
    }

    [Fact]
    public void Page_AsksOneQuestionWithThreeAnswers()
    {
        var page = Render<WelcomePage>();

        Assert.Equal("What do you want to add first?", page.Find("h2").TextContent);
        Assert.Equal(["Cash", "Bonds", "Investments"], page.FindAll("li b").Select(kind => kind.TextContent));
        Assert.Equal(6, page.FindAll("a").Count);
        Assert.Empty(page.FindAll("img"));
        Assert.DoesNotContain("account", page.Markup, StringComparison.OrdinalIgnoreCase);
    }
}
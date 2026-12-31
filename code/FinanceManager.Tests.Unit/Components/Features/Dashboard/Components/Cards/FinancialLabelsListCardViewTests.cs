using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards;

[Trait("Category", "Unit")]
public class FinancialLabelsListCardViewTests
{
    private static BunitContext Context()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        return context;
    }

    [Fact]
    public async Task LoadingEmptyAndFailedStates_RetryCallsParent()
    {
        await using var context = Context();
        var retried = false;
        var cut = context.Render<FinancialLabelsListCardView>(p => p.Add(x => x.IsLoading, true));
        Assert.NotEmpty(cut.FindAll(".mud-skeleton"));
        cut.Render(p => p.Add(x => x.IsLoading, false));
        Assert.Contains("No spending this month", cut.Markup);
        cut.Render(p => p.Add(x => x.SkippedCurrencies, ["USD"]));
        Assert.Contains("Skipped USD", cut.Markup);
        Assert.Contains("No spending could be converted", cut.Markup);
        cut.Render(p => p.Add(x => x.HasError, true).Add(x => x.OnRetry, () => { retried = true; }));
        var retry = cut.Find("[role=alert] button");
        Assert.Contains("Try again", retry.TextContent);
        retry.Click();
        Assert.True(retried);
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(1, null)]
    public async Task BiggestFirst_OpensMatchingPayments(int index, int? id)
    {
        await using var context = Context();
        var dialogs = new Mock<IDialogService>();
        context.Services.AddSingleton(dialogs.Object);
        var end = new DateTime(2026, 1, 14, 0, 0, 0, DateTimeKind.Utc);
        var cut = context.Render<FinancialLabelsListCardView>(p => p.Add(x => x.EndDateTime, end)
            .Add(x => x.CurrencyShortName, "EUR").Add(x => x.CurrencyId, 3)
            .Add(x => x.Data, [new("Unlabelled", 1), new("Rent", 2, 7)]));
        Assert.Contains("Month to date · 1–14 Jan 2026", cut.Markup);
        Assert.Contains("66.7% went to Rent", cut.Markup);
        var rows = cut.FindAll(".fm-label-row");
        Assert.Contains("2.00 EUR", rows[0].TextContent);
        rows[index].Click();
        dialogs.Verify(d => d.ShowAsync<LabelPaymentsDialog>(It.IsAny<string>(),
            It.Is<DialogParameters>(p => (int?)p["LabelId"] == id && (DateTime)p["End"]! == end && (int)p["CurrencyId"]! == 3),
            It.IsAny<DialogOptions>()), Times.Once);
    }
}
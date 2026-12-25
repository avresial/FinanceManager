using Bunit;
using FinanceManager.Components.Features.Transactions.Bonds.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Tests.Unit.Components.Features.Transactions;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Bonds.Components;

[Trait("Category", "Unit")]
public class BondTransactionRowTests
{
    private static readonly string[] _valuationLabels =
        ["Unit price at transaction", "Unit price now", "Value at transaction", "Value now", "Gain / loss"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClickingRow_ExpandsDetailsAndClickingAgainCollapsesThem(bool isMobile)
    {
        await using var context = CreateContext();
        var cut = RenderRow(context, isMobile);
        var row = cut.Find("[role='button']");

        Assert.Equal("false", row.GetAttribute("aria-expanded"));
        Assert.StartsWith("Poland Bond,", row.GetAttribute("aria-label"));
        Assert.Contains("change +2 units", row.GetAttribute("aria-label"));

        row.Click();

        Assert.Equal("true", cut.Find("[role='button']").GetAttribute("aria-expanded"));
        Assert.Contains("Issuer name", cut.Markup);
        Assert.Contains("Unit value", cut.Markup);
        Assert.Contains("+2 units", cut.Markup);
        Assert.Contains("Edit", cut.Markup);
        Assert.Contains("Delete", cut.Markup);

        cut.Find("[role='button']").Click();
        Assert.Equal("false", cut.Find("[role='button']").GetAttribute("aria-expanded"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeButton_ProvidesKeyboardActivation(bool isMobile)
    {
        await using var context = CreateContext();
        var cut = RenderRow(context, isMobile);

        var button = cut.Find("button.feed-summary");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.False(button.HasAttribute("disabled"));
        button.Click();

        Assert.Equal("true", cut.Find("[role='button']").GetAttribute("aria-expanded"));
        Assert.Contains("Issuer name", cut.Markup);
        Assert.Contains("Units", cut.Markup);
        Assert.Contains("+2 units", cut.Markup);
    }

    [Fact]
    public async Task SameBondEntries_IncludeTheirPostingDateAndUnitsInAccessibleNames()
    {
        await using var context = CreateContext();
        var first = RenderRow(context, false);
        var later = RenderRow(context, false, new DateTime(2026, 2, 2, 12, 0, 0, DateTimeKind.Utc));
        var firstName = first.Find("[role='button']").GetAttribute("aria-label");
        var laterName = later.Find("[role='button']").GetAttribute("aria-label");

        Assert.NotEqual(firstName, laterName);
        Assert.Contains("change +2 units", firstName);
        Assert.Contains("change +2 units", laterName);
    }

    [Fact]
    public async Task UnitsChange_UsesTheBodySize_WhenItIsTheOnlyValue()
    {
        await using var context = CreateContext();
        var cut = context.Render<BondTransactionRow>(p => p
            .Add(x => x.Entry, new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2m, 1)));
        cut.Find("[role='button']").Click();

        var change = cut.FindAll(".feed-extra .mud-typography.fm-tabular").Single(element => element.TextContent.Contains("+2"));

        Assert.Contains("mud-typography-body2", change.ClassName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Row_ShowsThePositionAfterTheEntry_InTheRowDetailsAndAccessibleName(bool isMobile)
    {
        await using var context = CreateContext();
        var cut = context.Render<BondTransactionRow>(p => p
            .Add(x => x.Entry, new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 3m, 1))
            .Add(x => x.BondName, "Poland Bond")
            .Add(x => x.PositionAfter, 18m)
            .Add(x => x.IsMobile, isMobile));

        Assert.Equal("Position: 18 units", cut.Find("[data-testid=bond-row-position]").TextContent.Trim());
        Assert.Contains("change +3 units, position 18 units; transaction details", cut.Find("[role='button']").GetAttribute("aria-label"));

        cut.Find("[role='button']").Click();
        Assert.Equal("18", cut.Find("[data-testid=bond-row-units]").TextContent.Trim());
        Assert.Contains(cut.FindAll(".feed-extra .mud-typography.fm-tabular"), element => element.TextContent.Trim() == "(+3)");
    }

    [Fact]
    public async Task Row_WithoutAPosition_ShowsOnlyTheUnitsChange()
    {
        await using var context = CreateContext();
        var cut = RenderRow(context, false);

        Assert.Empty(cut.FindAll("[data-testid=bond-row-position]"));
        Assert.DoesNotContain("position", cut.Find("[role='button']").GetAttribute("aria-label"));
        cut.Find("[role='button']").Click();
        Assert.Contains("Units change", cut.Markup);
        Assert.Empty(cut.FindAll("[data-testid=bond-row-units]"));
    }

    [Fact]
    public async Task FractionalUnits_IgnoreTheCurrentCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
            await using var context = CreateContext();
            var cut = context.Render<BondTransactionRow>(p => p
                .Add(x => x.Entry, new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2.5m, 1)));

            Assert.Contains("change +2.5 units", cut.Find("[role='button']").GetAttribute("aria-label"));
            Assert.Contains("+2.5 units", cut.Markup);
            Assert.DoesNotContain("2,5", cut.Markup);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public async Task Row_OffersEditAndRemove_AndRemovesThroughTheOwnerRoute()
    {
        var handler = new RecordingHttpHandler();
        var clock = new ManualTimeProvider();
        await using var context = CreateContext(handler, clock);
        var cut = context.Render<BondTransactionRow>(p => p
            .Add(x => x.Entry, new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2m, 1))
            .Add(x => x.BondName, "Poland Bond"));
        cut.Find("[role='button']").Click();
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => published++;

        Assert.Contains(cut.FindAll("button"), button => button.TextContent.Trim() == "Edit");
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Delete").Click();

        Assert.Equal("Poland Bond deleted.", context.Services.GetRequiredService<StatusMessages>().Current?.Text);
        Assert.Empty(handler.Requests);
        // The next entry can take the row's place before the delete is sent.
        cut.Render(p => p.Add(x => x.Entry, new BondEntry(8, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc), 1m, 1)));
        clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.Equal(1, published));
        var request = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Delete, "/api/transactions/bonds/7"), (request.Method, request.PathAndQuery));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpandedBuy_ShowsTheValuationOfTheBoughtUnits(bool isMobile)
    {
        await using var context = CreateContext();
        var cut = context.Render<BondTransactionRow>(p => p
            .Add(x => x.Entry, new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2m, 1))
            .Add(x => x.BondDetails, CreateDetails(withCalculationMethod: true))
            .Add(x => x.IsMobile, isMobile));

        Assert.DoesNotContain("Unit price now", cut.Markup);

        cut.Find("[role='button']").Click();

        Assert.Single(cut.FindAll(".feed-trend circle"));
        Assert.Contains("1 Jan 2027", cut.Markup);
        Assert.All(_valuationLabels, label => Assert.Contains(label, cut.Markup));
        var gainLoss = cut.FindAll(".feed-extra .mud-typography.fm-tabular").Last();
        Assert.Contains("mud-success-text", gainLoss.ClassName);
        Assert.Contains("%", gainLoss.TextContent);
    }

    [Fact]
    public async Task ExpandedBuy_ShowsTheValuationOnceBondDetailsLoad()
    {
        await using var context = CreateContext();
        var entry = new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2m, 1);
        var cut = context.Render<BondTransactionRow>(p => p.Add(x => x.Entry, entry));
        cut.Find("[role='button']").Click();
        Assert.DoesNotContain("Unit price now", cut.Markup);

        cut.Render(p => p.Add(x => x.Entry, entry).Add(x => x.BondDetails, CreateDetails(withCalculationMethod: true)));

        Assert.All(_valuationLabels, label => Assert.Contains(label, cut.Markup));
    }

    [Theory]
    [InlineData(-2, true)]
    [InlineData(2, false)]
    public async Task ExpandedRow_HidesTheValuation_WhenItCannotBeComputed(int units, bool withCalculationMethod)
    {
        await using var context = CreateContext();
        var cut = context.Render<BondTransactionRow>(p => p
            .Add(x => x.Entry, new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), units, 1))
            .Add(x => x.BondDetails, CreateDetails(withCalculationMethod)));

        cut.Find("[role='button']").Click();

        Assert.Contains("Unit value", cut.Markup);
        Assert.All(_valuationLabels, label => Assert.DoesNotContain(label, cut.Markup));
    }

    [Fact]
    public async Task ExpandedBuy_RevaluesOnlyWhenAnInputChanges()
    {
        await using var context = CreateContext();
        var entry = new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2m, 1);
        var details = CreateDetails(withCalculationMethod: true);
        var cut = context.Render<BondTransactionRow>(p => p.Add(x => x.Entry, entry).Add(x => x.BondDetails, details));
        cut.Find("[role='button']").Click();
        var valueNow = ValueNowText(cut);

        // Same inputs: a parent re-render reuses the last valuation, even though the (same) details object changed underneath.
        details.CalculationMethods[0] = details.CalculationMethods[0] with { Rate = 0.5m };
        cut.Render(p => p.Add(x => x.Entry, entry).Add(x => x.BondDetails, details));
        Assert.Equal(valueNow, ValueNowText(cut));

        // A new day is a new input, so the row revalues.
        ((FakeDateTimeProvider)context.Services.GetRequiredService<IDateTimeProvider>()).Advance(TimeSpan.FromDays(30));
        cut.Render(p => p.Add(x => x.Entry, entry).Add(x => x.BondDetails, details));
        Assert.NotEqual(valueNow, ValueNowText(cut));
    }

    [Fact]
    public async Task ExpandedBuy_HidesTheValuation_WhenTheCalculationMethodDataIsInvalid()
    {
        await using var context = CreateContext();
        var details = CreateDetails(withCalculationMethod: false);
        // The accrual model parses this date for every day it walks, so the valuation throws instead of returning.
        details.CalculationMethods.Add(new BondCalculationMethod { BondDetails = details, DateOperator = DateOperator.UntilDate, DateValue = "not-a-date", Rate = 0.0365m });
        var cut = context.Render<BondTransactionRow>(p => p
            .Add(x => x.Entry, new BondEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2m, 1))
            .Add(x => x.BondDetails, details));

        cut.Find("[role='button']").Click();

        Assert.Equal("true", cut.Find("[role='button']").GetAttribute("aria-expanded"));
        Assert.Contains("Unit value", cut.Markup);
        Assert.All(_valuationLabels, label => Assert.DoesNotContain(label, cut.Markup));
    }

    private static IRenderedComponent<BondTransactionRow> RenderRow(BunitContext context, bool isMobile, DateTime? postingDate = null)
    {
        var entry = new BondEntry(7, postingDate ?? new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), 2m, 1);

        return context.Render<BondTransactionRow>(p => p
            .Add(x => x.Entry, entry)
            .Add(x => x.BondDetails, CreateDetails(withCalculationMethod: false))
            .Add(x => x.IsMobile, isMobile));
    }

    private static string ValueNowText(IRenderedComponent<BondTransactionRow> cut) =>
        cut.FindAll(".feed-extra .mud-grid-item")
            .Single(item => item.TextContent.Trim().StartsWith("Value now", StringComparison.Ordinal))
            .TextContent.Trim();

    private static BondDetails CreateDetails(bool withCalculationMethod)
    {
        var details = new BondDetails
        {
            Id = 1,
            Name = "Poland Bond",
            Issuer = "Issuer name",
            Type = default,
            Currency = DefaultCurrency.PLN,
            UnitValue = 100m,
        };
        if (withCalculationMethod)
            details.CalculationMethods.Add(new BondCalculationMethod { BondDetails = details, DateOperator = DateOperator.UntilDate, DateValue = "2027-01-01", Rate = 0.0365m });
        return details;
    }

    private static BunitContext CreateContext(RecordingHttpHandler? handler = null, ManualTimeProvider? clock = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages(clock);
        context.Services.AddSingleton(new TransactionDataSynchronizationService());
        context.Services.AddSingleton(NullLogger<BondTransactionRow>.Instance);
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(new DateTime(2026, 3, 2, 12, 0, 0, DateTimeKind.Utc)));
        var settings = new Mock<FinanceManager.Domain.Identity.Services.ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(new BondTransactionsHttpClient((handler ?? new RecordingHttpHandler()).CreateClient()));
        return context;
    }
}
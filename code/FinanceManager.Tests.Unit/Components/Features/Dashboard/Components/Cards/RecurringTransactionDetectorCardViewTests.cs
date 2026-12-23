using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Domain.Labels.Entities;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards;

[Trait("Category", "Unit")]
public sealed class RecurringTransactionDetectorCardViewTests
{
    private static readonly DateOnly _today = new(2026, 7, 15);

    [Fact]
    public async Task Total_ShowsWhatIsLeftToPayOutOfTheMonth()
    {
        await using var context = CreateContext();

        var cut = Render(context, Item("Netflix", 67m, new(2026, 6, 28)), Item("Rent", 1_000m, new(2026, 7, 4)));

        Assert.Equal("67.00 PLN", Text(cut.Find(".fm-subtotal-amount")));
        Assert.Equal("still to pay in July, out of 1,067.00 PLN", Text(cut.Find(".fm-subtotal-caption")));
    }

    [Fact]
    public async Task Rows_ShowEachSubscriptionOnceWithItsNextPaymentInDateOrder()
    {
        await using var context = CreateContext();

        var cut = Render(context,
            Item("Insurance", 300m, new(2026, 3, 10), RecurringCadence.Annual),
            Item("Veg box", 59m, new(2026, 7, 10), RecurringCadence.Weekly),
            Item("iCloud", 15m, new(2026, 6, 15)));

        Assert.Equal(["iCloud", "Veg box", "Insurance"], Names(cut));
        Assert.Equal(["Today · Monthly", "Friday, 17 Jul · Weekly", "Wednesday, 10 Mar · Annual"], cut.FindAll(".fm-subpay-when").Select(Text));
    }

    [Fact]
    public async Task EverythingPaid_ShowsZeroAndNextMonthsPayments()
    {
        await using var context = CreateContext();

        var cut = Render(context, Item("Netflix", 67m, new(2026, 7, 5)));

        Assert.Equal("0.00 PLN", Text(cut.Find(".fm-subtotal-amount")));
        Assert.Equal("still to pay in July, out of 67.00 PLN", Text(cut.Find(".fm-subtotal-caption")));
        Assert.Equal("Wednesday, 5 Aug · Monthly", Text(cut.Find(".fm-subpay-when")));
    }

    [Fact]
    public async Task Row_IsALinkToThePage_AndShowsAPriceIncrease()
    {
        await using var context = CreateContext();
        var netflix = Item("Netflix", 67m, new(2026, 6, 28));
        netflix.PreviousAmount = 64m;

        var cut = Render(context, netflix);

        var row = cut.Find("a.fm-subpay-row");
        Assert.Equal("/Subscriptions", row.GetAttribute("href"));
        Assert.Contains("Netflix", row.TextContent);
        Assert.Equal("+3.00 PLN", Text(row.QuerySelector(".fm-subpay-increase")!));
        Assert.Empty(cut.FindAll("button.fm-subpay-row"));
    }

    [Fact]
    public async Task SubscriptionWithoutARate_KeepsItsCurrencyAndIsLeftOutOfTheTotal()
    {
        await using var context = CreateContext();
        var cloudbox = Item("Cloudbox", 10m, new(2026, 6, 20));
        cloudbox.Currency = "USD";
        cloudbox.PreviousAmount = 9m;

        var cut = Render(context, Item("Streambox", 67m, new(2026, 6, 28)), cloudbox);

        Assert.Equal("67.00 PLN", Text(cut.Find(".fm-subtotal-amount")));
        Assert.Equal("Without payments in USD: no exchange rate", Text(cut.Find("[data-testid=subscriptions-total-left-out]")));
        Assert.Equal(["10.00 USD", "67.00 PLN"], cut.FindAll(".fm-subpay-amount").Select(Text));
        Assert.Equal("+1.00 USD", Text(cut.Find(".fm-subpay-increase")));
    }

    [Fact]
    public async Task Header_IsCalledSubscriptionsAndLinksToThePage()
    {
        await using var context = CreateContext();

        var header = Render(context, Item("Netflix", 67m, new(2026, 6, 28))).Find("[data-testid=card-header]");

        Assert.Equal("Subscriptions", Text(header.QuerySelector("h2")!));
        var viewAll = header.QuerySelector("a[href='/Subscriptions']")!;
        Assert.Equal("View all", Text(viewAll));
        Assert.Equal("View all subscriptions", viewAll.GetAttribute("aria-label"));
    }

    [Fact]
    public async Task LoadingErrorAndEmptyStates_KeepTheCardHeight()
    {
        await using var context = CreateContext();
        var retried = false;

        var loading = context.Render<RecurringTransactionDetectorCardView>(p => p.Add(x => x.Height, "390px").Add(x => x.IsLoading, true));
        var error = context.Render<RecurringTransactionDetectorCardView>(p => p
            .Add(x => x.Height, "390px").Add(x => x.HasError, true).Add(x => x.OnRetry, () => retried = true));
        var empty = context.Render<RecurringTransactionDetectorCardView>(p => p.Add(x => x.Height, "390px"));
        await error.FindAll("button").Single(x => Text(x) == "Retry").ClickAsync(new());

        Assert.NotNull(loading.Find("[data-testid=subscriptions-card-loading]"));
        Assert.Contains("Unable to load subscriptions.", error.Markup);
        Assert.True(retried);
        Assert.Contains("No active subscriptions", empty.Markup);
        Assert.All([loading, error, empty], x =>
            Assert.Contains("height:390px", x.Find("[data-testid=recurring-transactions-card]").GetAttribute("style")));
    }

    private static IRenderedComponent<RecurringTransactionDetectorCardView> Render(BunitContext context, params RecurringTransactionResult[] items) =>
        context.Render<RecurringTransactionDetectorCardView>(parameters => parameters
            .Add(x => x.Subscriptions, [.. items])
            .Add(x => x.Today, _today)
            .Add(x => x.Currency, "PLN"));

    private static List<string> Names(IRenderedComponent<RecurringTransactionDetectorCardView> cut) =>
        cut.FindAll(".fm-subpay-name").Select(Text).ToList();

    private static string Text(IElement element) => element.TextContent.Trim();

    private static RecurringTransactionResult Item(
        string name, decimal amount, DateTime lastCharge, RecurringCadence cadence = RecurringCadence.Monthly) =>
        new(name, amount)
        {
            PatternId = Guid.NewGuid(),
            Cadence = cadence,
            LastChargeDate = lastCharge,
            LastAmount = amount,
            Currency = "PLN",
            PreviousAmount = amount,
            Charges = [new(lastCharge, amount, "PLN")]
        };

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        return context;
    }
}
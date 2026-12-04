using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Components.Crud;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Components.Crud;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Models;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Features.Transactions.Investments.Components;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

[Trait("Category", "Unit")]
public class AddTransactionDialogTests
{
    [Fact]
    public async Task OpensOnTheInitialKind_AndTheToggleSwapsTheForm()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.InitialKind, TransactionKind.Bond));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddBondEntry>()));
        Assert.Empty(cut.FindComponents<AddCurrencyEntry>());

        await Select(cut, "Cash");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddCurrencyEntry>()));
        Assert.Empty(cut.FindComponents<AddBondEntry>());

        await Select(cut, "Investment");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));
        Assert.Empty(cut.FindComponents<AddCurrencyEntry>());
    }

    [Fact]
    public async Task ChangingTheKind_DiscardsWhatWasTyped()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddCurrencyEntry>()));
        cut.FindComponent<AddCurrencyEntry>().Instance.Description = "half typed";

        await Select(cut, "Bond");
        await Select(cut, "Cash");

        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.FindComponent<AddCurrencyEntry>().Instance.Description));
    }

    [Fact]
    public async Task InvestmentForm_RendersWithoutANestedOverlay()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.InitialKind, TransactionKind.Investment));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));

        Assert.Single(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindComponent<InvestmentTransactionFormBody>().FindAll("[role=dialog]"));
    }

    [Fact]
    public async Task CancelClosesTheDialog()
    {
        await using var context = CreateContext();
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.VisibleChanged, value => visible = value));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddCurrencyEntry>()));

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Cancel").Click();

        Assert.False(visible);
    }

    [Fact]
    public async Task EscapeClosesTheDialog_AndOtherKeysDoNot()
    {
        await using var context = CreateContext();
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.VisibleChanged, value => visible = value));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddCurrencyEntry>()));

        await cut.Find("[data-testid=add-transaction-dialog]").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "a" });
        Assert.Null(visible);
        await cut.Find("[data-testid=add-transaction-dialog]").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });

        Assert.False(visible);
    }

    [Fact]
    public async Task OpeningTheDialog_MovesFocusIntoIt()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, false));

        cut.Render(p => p.Add(x => x.Visible, true));

        cut.WaitForAssertion(() => context.JSInterop.VerifyFocusAsyncInvoke());
    }

    [Fact]
    public async Task ASavedInvestment_RaisesOnSaved_AndCloses()
    {
        await using var context = CreateContext();
        var saved = 0;
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.InitialKind, TransactionKind.Investment)
            .Add(x => x.OnSaved, () => saved++)
            .Add(x => x.VisibleChanged, value => visible = value));
        var body = cut.FindComponent<InvestmentTransactionFormBody>();

        await cut.InvokeAsync(() => body.Instance.OnSaved.InvokeAsync());

        Assert.Equal(1, saved);
        Assert.False(visible);
    }

    [Fact]
    public async Task ASavedSale_OffersToRecordTheProceeds_AndNothingIsBookedUntilAccepted()
    {
        var http = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(http);
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var provider = context.Render<MudSnackbarProvider>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 10m, unitPrice: 25m, fee: 5m));

        var prompt = Assert.Single(snackbar.ShownSnackbars);
        Assert.Equal("Sale added. Record the 245.00 USD proceeds as cash?", prompt.Message);
        // The prompt is neutral and carries the class that scopes its one-line action style in app.css.
        Assert.Equal(Severity.Normal, prompt.Severity);
        provider.WaitForAssertion(() => Assert.Single(provider.FindAll(".fm-sale-proceeds-prompt")));
        provider.WaitForAssertion(() => Assert.Single(provider.FindAll("button"), button => button.TextContent.Trim() == "Record cash"));
        Assert.DoesNotContain(http.Requests, request => request.Method == HttpMethod.Post && request.PathAndQuery.Contains("/cash", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ASavedBuy_IsAnnouncedPlainly_WithoutAPrompt()
    {
        await using var context = CreateContext();
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Buy));

        Assert.Equal("Transaction added.", Assert.Single(snackbar.ShownSnackbars).Message);
    }

    [Fact]
    public async Task ASaleWithNoProceeds_IsAnnouncedPlainly_WithoutAPrompt()
    {
        await using var context = CreateContext();
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 1m, unitPrice: 5m, fee: 5m));

        Assert.Equal("Transaction added.", Assert.Single(snackbar.ShownSnackbars).Message);
    }

    [Fact]
    public async Task AnUnpricedInstrument_IsAnnouncedByTheForm_NotAgainByTheDialog()
    {
        await using var context = CreateContext();
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Buy) with { AutomaticPricesAvailable = false });

        Assert.Empty(snackbar.ShownSnackbars);
    }

    [Fact]
    public async Task ASecondSale_ReplacesThePreviousPrompt()
    {
        await using var context = CreateContext();
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 1m, unitPrice: 100m));
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 3m, unitPrice: 100m));

        Assert.Equal("Sale added. Record the 300.00 USD proceeds as cash?", Assert.Single(snackbar.ShownSnackbars).Message);
    }

    [Fact]
    public async Task TheDialogLeaving_TakesItsPromptAway()
    {
        await using var context = CreateContext();
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var cut = RenderOnInvestment(context);
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell));
        Assert.Single(snackbar.ShownSnackbars);

        cut.Instance.Dispose();

        Assert.Empty(snackbar.ShownSnackbars);
    }

    [Fact]
    public async Task AcceptingThePrompt_ReopensTheDialogOnCash_PrefilledWithTheProceeds()
    {
        await using var context = CreateContext();
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var provider = context.Render<MudSnackbarProvider>();
        var visible = true;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.InitialKind, TransactionKind.Investment)
            .Add(x => x.VisibleChanged, value => visible = value));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 10m, unitPrice: 25m, fee: 5m));
        Assert.False(visible);
        cut.Render(p => p.Add(x => x.Visible, false));

        Assert.Single(snackbar.ShownSnackbars);
        provider.WaitForAssertion(() => Assert.Single(provider.FindAll("button"), button => button.TextContent.Trim() == "Record cash"));
        await provider.InvokeAsync(() => provider.FindAll("button").Single(button => button.TextContent.Trim() == "Record cash").Click());
        Assert.True(visible);
        cut.Render(p => p.Add(x => x.Visible, true));

        var cash = cut.WaitForComponent<AddCurrencyEntry>();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(245m, cash.Instance.BalanceChange);
            Assert.Equal("Sale of 10 AAPL", cash.Instance.Description);
        });
    }

    [Fact]
    public async Task OpeningTheDialogLater_StartsOnTheInitialKind_WithoutTheProceeds()
    {
        await using var context = CreateContext();
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var cut = RenderOnInvestment(context);
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell));
        Assert.Single(snackbar.ShownSnackbars);
        cut.Render(p => p.Add(x => x.Visible, false));

        cut.Render(p => p.Add(x => x.Visible, true));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));
        Assert.Empty(cut.FindComponents<AddCurrencyEntry>());
    }

    [Fact]
    public async Task APrefillInACurrencyThePickerLacks_FillsDateAndDescription_ButLeavesTheAmountAndCurrencyAlone()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddCurrencyEntry>(p => p
            .Add(x => x.Prefill, new CashEntryPrefill(878.50m, "XYZ", new DateOnly(2026, 11, 20), "Sale of 10 VUSA")));

        cut.WaitForAssertion(() => Assert.Equal("Sale of 10 VUSA", cut.Instance.Description));
        Assert.Null(cut.Instance.BalanceChange);
        Assert.Equal(new DateTime(2026, 11, 20), cut.FindComponent<MudDatePicker>().Instance.Date);
        Assert.Equal("PLN", cut.FindComponent<MudNumericField<decimal?>>().Instance.AdornmentText);
    }

    [Fact]
    public async Task APrefillInAKnownCurrency_FillsTheAmountAndSelectsIt()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddCurrencyEntry>(p => p
            .Add(x => x.Prefill, new CashEntryPrefill(878.50m, "usd", new DateOnly(2026, 11, 20), "Sale of 10 VUSA")));

        cut.WaitForAssertion(() => Assert.Equal(878.50m, cut.Instance.BalanceChange));
        Assert.Equal("USD", cut.FindComponent<MudNumericField<decimal?>>().Instance.AdornmentText);
    }

    private static IRenderedComponent<AddTransactionDialog> RenderOnInvestment(BunitContext context)
    {
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.InitialKind, TransactionKind.Investment));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));
        return cut;
    }

    // The form raises OnAdded with the trade the server created, then OnSaved.
    private static Task AddTradeAsync(IRenderedComponent<AddTransactionDialog> cut, InvestmentTransactionDto trade) =>
        cut.InvokeAsync(async () =>
        {
            var body = cut.FindComponent<InvestmentTransactionFormBody>().Instance;
            await body.OnAdded.InvokeAsync(trade);
            await body.OnSaved.InvokeAsync();
        });

    private static InvestmentTransactionDto Trade(InvestmentTransactionTypeDto type, decimal quantity = 1m, decimal unitPrice = 100m, decimal? fee = null) =>
        new(1, 1, 7, type, quantity, unitPrice, "USD", new DateOnly(2026, 11, 20), fee, null, "AAPL");

    private static Task Select(IRenderedComponent<AddTransactionDialog> cut, string text) =>
        cut.InvokeAsync(() => cut.FindComponents<MudToggleItem<TransactionKind>>().Single(item => item.Instance.Text == text).Find("button, .mud-toggle-item").Click());

    private static BunitContext CreateContext(RecordingHttpHandler? handler = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var http = (handler ?? RecordingHttpHandler.ForEntryForms()).CreateClient();
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new FinancialLabelHttpClient(http));
        context.Services.AddSingleton(new BondDetailsHttpClient(http));
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        context.Services.AddSingleton(new BondTransactionsHttpClient(http));
        context.Services.AddSingleton(new InvestmentTradesHttpClient(http));
        context.Services.AddSingleton(new InstrumentSearchHttpClient(http));
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(DateTime.UtcNow));
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        return context;
    }
}
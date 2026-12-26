using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Portfolio.Components;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Components.Crud;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Components.Crud;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Models;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Features.Transactions.Investments.Components;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

[Trait("Category", "Unit")]
public class AddTransactionDialogTests
{
    [Fact]
    public async Task OpensOnTheInitialKind_AndTheToggleSwapsTheForm()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.InitialKind, AddTransactionKind.Bond));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddBondEntry>()));
        AssertShown(cut, "bond");

        await Select(cut, "Cash");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddCurrencyEntry>()));
        AssertShown(cut, "cash");

        await Select(cut, "Investment");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));
        AssertShown(cut, "investment");

        await Select(cut, "Dividend");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<DividendPaymentFormBody>()));
        AssertShown(cut, "dividend");

        await Select(cut, "Bond");
        AssertShown(cut, "bond");
        Assert.Single(cut.FindComponents<AddBondEntry>());
    }

    [Fact]
    public async Task SwitchingTheKindAndBack_KeepsWhatWasTypedInEveryForm()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true));
        await cut.InvokeAsync(() => TextField<AddCurrencyEntry>(cut, "Description").ValueChanged.InvokeAsync("half typed cash"));
        await Select(cut, "Bond");
        await cut.InvokeAsync(() => TextField<AddBondEntry>(cut, "Description").ValueChanged.InvokeAsync("half typed bond"));
        await Select(cut, "Investment");
        await cut.InvokeAsync(() => TextField<InvestmentTransactionFormBody>(cut, "Notes").ValueChanged.InvokeAsync("half typed trade"));
        await Select(cut, "Dividend");
        await cut.InvokeAsync(() => TextField<DividendPaymentFormBody>(cut, "Notes").ValueChanged.InvokeAsync("half typed dividend"));

        await Select(cut, "Cash");
        Assert.Equal("half typed cash", TextField<AddCurrencyEntry>(cut, "Description").GetState(x => x.Value));
        await Select(cut, "Bond");
        Assert.Equal("half typed bond", TextField<AddBondEntry>(cut, "Description").GetState(x => x.Value));
        await Select(cut, "Investment");
        Assert.Equal("half typed trade", TextField<InvestmentTransactionFormBody>(cut, "Notes").GetState(x => x.Value));
        await Select(cut, "Dividend");
        Assert.Equal("half typed dividend", TextField<DividendPaymentFormBody>(cut, "Notes").GetState(x => x.Value));
    }

    [Theory]
    [InlineData("Cancel")]
    [InlineData("Escape")]
    [InlineData("Save")]
    public async Task ReopeningTheDialog_StartsWithEmptyForms(string closeBy)
    {
        await using var context = CreateContext();
        var visible = true;
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.VisibleChanged, value => visible = value));
        cut.FindComponent<AddCurrencyEntry>().Instance.Description = "half typed cash";
        await Select(cut, "Investment");
        await cut.InvokeAsync(() => TextField<InvestmentTransactionFormBody>(cut, "Notes").ValueChanged.InvokeAsync("half typed trade"));

        await (closeBy switch
        {
            "Cancel" => cut.InvokeAsync(() => cut.Find("[data-testid=add-transaction-form-investment]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Cancel").ClickAsync()),
            "Escape" => cut.Find("[data-testid=add-transaction-dialog]").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }),
            _ => AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Buy))
        });
        Assert.False(visible);
        cut.Render(p => p.Add(x => x.Visible, false));
        cut.Render(p => p.Add(x => x.Visible, true));

        AssertShown(cut, "cash");
        Assert.Empty(cut.FindComponents<InvestmentTransactionFormBody>());
        Assert.Equal(string.Empty, cut.FindComponent<AddCurrencyEntry>().Instance.Description);
        await Select(cut, "Investment");
        Assert.True(string.IsNullOrEmpty(TextField<InvestmentTransactionFormBody>(cut, "Notes").GetState(x => x.Value)));
    }

    [Fact]
    public async Task AFormLoadsItsDataWhenItIsFirstChosen_AndNotAgain()
    {
        var http = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(http);
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true));
        cut.WaitForAssertion(() => Assert.Contains(http.Requests, r => r.PathAndQuery.Contains("/api/Currency/GetAll")));
        Assert.DoesNotContain(http.Requests, r => r.PathAndQuery.Contains("/api/dividends"));
        Assert.Empty(cut.FindComponents<AddBondEntry>());
        Assert.Empty(cut.FindComponents<InvestmentTransactionFormBody>());
        Assert.Empty(cut.FindComponents<DividendPaymentFormBody>());

        await Select(cut, "Dividend");
        cut.WaitForAssertion(() => Assert.Single(http.Requests, r => r.PathAndQuery == "/api/dividends/holdings"));
        await Select(cut, "Cash");
        await Select(cut, "Dividend");

        Assert.Single(http.Requests, r => r.PathAndQuery == "/api/dividends/holdings");
    }

    [Fact]
    public async Task SavingTheShownForm_DoesNotSaveAHiddenOne()
    {
        var handler = RecordingHttpHandler.ForEntryForms(
            holdings: [new DividendHoldingOption(42, "Example World ETF", "EXWD", "XLON", "USD")]);
        await using var context = CreateContext(handler);
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.VisibleChanged, value => visible = value));
        // Complete enough to be saved, had it been the shown form.
        await cut.InvokeAsync(() => TextField<AddCurrencyEntry>(cut, "Description").ValueChanged.InvokeAsync("Groceries"));
        await cut.InvokeAsync(() => cut.Find("input[data-testid=entry-amount]").InputAsync("-12,00"));
        await Select(cut, "Dividend");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>()));
        await cut.InvokeAsync(() => cut.FindComponent<DividendPaymentFormBody>().FindComponent<MudNumericField<decimal?>>().Instance.ValueChanged.InvokeAsync(50m));

        await cut.InvokeAsync(() => cut.FindAll("[data-testid=add-transaction-form-dividend] button").Single(b => b.TextContent.Trim() == "Add").ClickAsync());

        cut.WaitForAssertion(() => Assert.False(visible));
        Assert.Equal("/api/dividends", Assert.Single(handler.Requests, r => r.Method == HttpMethod.Post).PathAndQuery);
    }

    [Theory]
    [InlineData(AddTransactionKind.Cash)]
    [InlineData(AddTransactionKind.Bond)]
    [InlineData(AddTransactionKind.Investment)]
    public async Task WhileAFormIsSaving_TheDialogStaysOpenOnIt(AddTransactionKind kind)
    {
        await using var context = CreateContext();
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true).Add(x => x.InitialKind, kind).Add(x => x.VisibleChanged, value => visible = value));
        var savingChanged = kind switch
        {
            AddTransactionKind.Bond => cut.FindComponent<AddBondEntry>().Instance.IsSavingChanged,
            AddTransactionKind.Investment => cut.FindComponent<InvestmentTransactionFormBody>().Instance.IsSavingChanged,
            _ => cut.FindComponent<AddCurrencyEntry>().Instance.IsSavingChanged
        };

        await cut.InvokeAsync(() => savingChanged.InvokeAsync(true));

        Assert.True(cut.FindComponent<MudToggleGroup<AddTransactionKind>>().Instance.Disabled);
        await cut.Find("[data-testid=add-transaction-dialog]").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Null(visible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACashSave_HoldsTheDialogWhileItRuns_AndClosesItOnlyWhenItSucceeds(bool succeeds)
    {
        var postStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new DelayedSaveHandler(postStarted, postResponse, () => { }, "/api/transactions/cash");
        await using var context = CreateContext(handler);
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.VisibleChanged, value => visible = value));
        await cut.InvokeAsync(() => TextField<AddCurrencyEntry>(cut, "Description").ValueChanged.InvokeAsync("Groceries"));
        await cut.InvokeAsync(() => cut.Find("input[data-testid=entry-amount]").InputAsync("-12,00"));

        var save = cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").ClickAsync());
        await postStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<MudToggleGroup<AddTransactionKind>>().Instance.Disabled));
        Assert.Null(visible);

        postResponse.SetResult(succeeds
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new CurrencyTransactionLogItemDto(1, new DateTime(2026, 11, 20), -12m, "Groceries", 0, "PLN", null, []))
            }
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await save;
        cut.WaitForAssertion(() => Assert.False(cut.FindComponent<MudToggleGroup<AddTransactionKind>>().Instance.Disabled));
        cut.WaitForAssertion(() => Assert.Equal(succeeds ? false : null, visible));
    }

    [Fact]
    public async Task AcceptingThePromptWhileAnotherFormIsSaving_OffersItAgain()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell));
        var first = messages.Current;
        Assert.NotNull(first);
        await cut.InvokeAsync(() => cut.FindComponent<InvestmentTransactionFormBody>().Instance.IsSavingChanged.InvokeAsync(true));

        await cut.InvokeAsync(messages.PressAsync);

        Assert.NotSame(first, messages.Current);
        Assert.Equal("Record cash", messages.Current?.ActionName);
        AssertShown(cut, "investment");
        Assert.Empty(cut.FindComponents<AddCurrencyEntry>());
    }

    [Fact]
    public async Task LeavingTheInvestmentForm_CancelsAPendingInstrumentSearch()
    {
        var http = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(http);
        var cut = RenderOnInvestment(context);
        var instrument = cut.FindComponent<MudAutocomplete<InvestmentInstrumentOptionDto>>();
        await instrument.Find("input").InputAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "EXWD" });

        await Select(cut, "Cash");
        await Task.Delay(500, Xunit.TestContext.Current.CancellationToken);

        Assert.False(instrument.Instance.Open);
        Assert.DoesNotContain(http.Requests, r => r.PathAndQuery.Contains("EXWD"));
    }

    [Fact]
    public async Task InvestmentForm_RendersWithoutANestedOverlay()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.InitialKind, AddTransactionKind.Investment));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));

        Assert.Single(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindComponent<InvestmentTransactionFormBody>().FindAll("[role=dialog]"));
    }

    [Fact]
    public async Task DividendForm_RendersWithoutANestedOverlay()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.InitialKind, AddTransactionKind.Dividend));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<DividendPaymentFormBody>()));

        Assert.Single(cut.FindAll("[role=dialog]"));
        var trap = cut.FindComponent<MudFocusTrap>();
        Assert.False(trap.Instance.Disabled);
        Assert.Single(trap.FindComponents<DividendPaymentFormBody>());
        Assert.Empty(cut.FindComponent<DividendPaymentFormBody>().FindAll("[role=dialog]"));
    }

    [Fact]
    public async Task DividendDialog_TrapsFocusAndHonorsEscapeOnlyOutsideASave()
    {
        await using var context = CreateContext();
        bool? visible = null;
        var cut = context.Render<DividendPaymentForm>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.DefaultCurrency, "PLN")
            .Add(x => x.VisibleChanged, value => visible = value));
        var trap = cut.FindComponent<MudFocusTrap>();
        Assert.False(trap.Instance.Disabled);
        var body = trap.FindComponent<DividendPaymentFormBody>();
        Assert.True(body.Instance.FocusAmountOnOpen);
        var dialog = cut.Find("[data-testid=dividend-dialog-body]");

        await dialog.KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Tab" });
        Assert.Null(visible);
        await cut.InvokeAsync(() => body.Instance.IsSavingChanged.InvokeAsync(true));
        await dialog.KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Null(visible);
        await cut.InvokeAsync(() => body.Instance.IsSavingChanged.InvokeAsync(false));
        await dialog.KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.False(visible);
    }

    [Fact]
    public async Task DividendDialog_FocusesTheTrapAndAcceptsEscapeWhenLookupsFail()
    {
        using var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await using var context = CreateContext(handler);
        bool? visible = null;

        var cut = context.Render<DividendPaymentForm>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.VisibleChanged, value => visible = value));

        cut.WaitForAssertion(() => Assert.Contains("Retry", cut.Markup));
        Assert.Empty(cut.FindComponents<MudNumericField<decimal?>>());
        var trap = cut.FindComponent<MudFocusTrap>();
        Assert.False(trap.Instance.Disabled);
        Assert.Equal(DefaultFocus.Element, trap.Instance.DefaultFocus);
        cut.WaitForAssertion(() => context.JSInterop.VerifyFocusAsyncInvoke());
        await cut.Find("[data-testid=dividend-dialog-body]").KeyDownAsync(
            new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.False(visible);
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

        await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Cancel").ClickAsync());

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
            .Add(x => x.InitialKind, AddTransactionKind.Investment)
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
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 10m, unitPrice: 25m, fee: 5m));

        var prompt = messages.Current!;
        Assert.Equal("Sale added. Record the 245.00 USD proceeds as cash?", prompt.Text);
        // It waits for an answer; nothing is lost when it is overlooked for a while.
        Assert.Equal(("Record cash", null), (prompt.ActionName, prompt.Duration));
        Assert.DoesNotContain(http.Requests, request => request.Method == HttpMethod.Post && request.PathAndQuery.Contains("/cash", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ASavedBuy_IsAnnouncedPlainly_WithoutAPrompt()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Buy));

        Assert.Equal("Transaction added.", messages.Current?.Text);
    }

    [Fact]
    public async Task ASaleWithNoProceeds_IsAnnouncedPlainly_WithoutAPrompt()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 1m, unitPrice: 5m, fee: 5m));

        Assert.Equal("Transaction added.", messages.Current?.Text);
    }

    [Fact]
    public async Task AnUnpricedInstrument_IsAnnouncedByTheForm_NotAgainByTheDialog()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Buy) with { AutomaticPricesAvailable = false });

        Assert.Null(messages.Current);
    }

    [Fact]
    public async Task ASaleOfAnUnpricedInstrument_TellsBothInOneMessage()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 3m, unitPrice: 100m) with { AutomaticPricesAvailable = false });

        Assert.Equal("Sale added, without automatic prices for now. Record the 300.00 USD proceeds as cash?", messages.Current?.Text);
    }

    [Fact]
    public async Task ASecondSale_ReplacesThePreviousPrompt()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);

        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 1m, unitPrice: 100m));
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 3m, unitPrice: 100m));

        Assert.Equal("Sale added. Record the 300.00 USD proceeds as cash?", messages.Current?.Text);
    }

    [Fact]
    public async Task TheDialogLeaving_TakesItsPromptAway()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell));
        Assert.NotNull(messages.Current);

        cut.Instance.Dispose();

        Assert.Null(messages.Current);
    }

    [Fact]
    public async Task AcceptingThePrompt_ReopensTheDialogOnCash_PrefilledWithTheProceeds()
    {
        await using var context = CreateContext();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var visible = true;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.InitialKind, AddTransactionKind.Investment)
            .Add(x => x.VisibleChanged, value => visible = value));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell, quantity: 10m, unitPrice: 25m, fee: 5m));
        Assert.False(visible);
        cut.Render(p => p.Add(x => x.Visible, false));

        Assert.NotNull(messages.Current);
        await cut.InvokeAsync(messages.PressAsync);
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
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = RenderOnInvestment(context);
        await AddTradeAsync(cut, Trade(InvestmentTransactionTypeDto.Sell));
        Assert.NotNull(messages.Current);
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
        Assert.Equal("true", cut.FindAll("button").Single(button => button.TextContent.Trim() == "Received").GetAttribute("aria-checked"));
        Assert.Equal(new DateTime(2026, 11, 20), cut.FindComponent<MudDatePicker>().Instance.Date);
        Assert.Equal("PLN", cut.FindComponent<MudSelect<Currency>>().Instance.GetState(x => x.Value)?.ShortName);
    }

    [Fact]
    public async Task APrefillInAKnownCurrency_FillsTheAmountAndSelectsIt()
    {
        await using var context = CreateContext();
        var cut = context.Render<AddCurrencyEntry>(p => p
            .Add(x => x.Prefill, new CashEntryPrefill(878.50m, "usd", new DateOnly(2026, 11, 20), "Sale of 10 VUSA")));

        cut.WaitForAssertion(() => Assert.Equal(878.50m, cut.Instance.BalanceChange));
        Assert.Equal("USD", cut.FindComponent<MudSelect<Currency>>().Instance.GetState(x => x.Value)?.ShortName);
    }

    private static IRenderedComponent<AddTransactionDialog> RenderOnInvestment(BunitContext context)
    {
        var cut = context.Render<AddTransactionDialog>(p => p.Add(x => x.Visible, true).Add(x => x.InitialKind, AddTransactionKind.Investment));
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

    [Fact]
    public async Task SelectingDividendAndSaving_PostsThroughDividendClient_RaisesOnSaved_AndCloses()
    {
        var handler = RecordingHttpHandler.ForEntryForms(
            holdings: [new DividendHoldingOption(42, "Vanguard FTSE All-World", "VWCE", "XLON", "USD")]);
        await using var context = CreateContext(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var saved = 0;
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.OnSaved, () => saved++)
            .Add(x => x.VisibleChanged, value => visible = value));

        await Select(cut, "Dividend");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>(), s => s.Instance.Label == "Holding"));

        // The cash form the dialog opened on is still mounted, so the fields are looked up in the dividend form.
        var form = cut.FindComponent<DividendPaymentFormBody>();
        var datePicker = form.FindComponent<MudDatePicker>();
        await cut.InvokeAsync(() => datePicker.Instance.DateChanged.InvokeAsync(new DateTime(2026, 9, 15)));
        var cashField = cut.FindComponents<MudNumericField<decimal?>>().Single(f => f.Instance.Label == "Cash received");
        await cut.InvokeAsync(() => cashField.Instance.ValueChanged.InvokeAsync(125.50m));
        var notesField = form.FindComponents<MudTextField<string>>().Single(f => f.Instance.Label == "Notes");
        await cut.InvokeAsync(() => notesField.Instance.ValueChanged.InvokeAsync("Quarterly payout"));

        var saveButton = cut.FindAll("[data-testid=add-transaction-form-dividend] button").Single(b => b.TextContent.Trim() == "Add");
        Assert.False(saveButton.HasAttribute("disabled"));
        await cut.InvokeAsync(() => cut.FindAll("[data-testid=add-transaction-form-dividend] button").Single(b => b.TextContent.Trim() == "Add").ClickAsync());

        var post = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Post && r.PathAndQuery == "/api/dividends");
        var payload = JsonSerializer.Deserialize<DividendPaymentRequest>(post.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(payload);
        Assert.Equal(42, payload!.AssetListingId);
        Assert.Equal(new DateOnly(2026, 9, 15), payload.PaymentDate);
        Assert.Equal(125.50m, payload.Amount);
        Assert.Equal("USD", payload.Currency);
        Assert.Equal("Quarterly payout", payload.Notes);
        Assert.Equal("Dividend recorded.", messages.Current?.Text);
        Assert.Equal(1, saved);
        Assert.False(visible);
    }

    [Fact]
    public async Task PressingEscapeMidDividendSave_DoesNotCloseOrAbort_AndCompletesSave()
    {
        var postStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var postCancelled = false;
        using var handler = new DelayedSaveHandler(postStarted, postResponse, () => postCancelled = true);
        await using var context = CreateContext(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var saved = 0;
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.InitialKind, AddTransactionKind.Dividend)
            .Add(x => x.OnSaved, () => saved++)
            .Add(x => x.VisibleChanged, value => visible = value));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>(), s => s.Instance.Label == "Holding"));

        var cashField = cut.FindComponents<MudNumericField<decimal?>>().Single(f => f.Instance.Label == "Cash received");
        await cut.InvokeAsync(() => cashField.Instance.ValueChanged.InvokeAsync(50m));

        var save = cut.InvokeAsync(() => cut.FindAll("[data-testid=add-transaction-form-dividend] button").Single(b => b.TextContent.Trim() == "Add").ClickAsync());
        await postStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);

        Assert.True(cut.FindComponent<MudToggleGroup<AddTransactionKind>>().Instance.Disabled);
        await cut.Find("[data-testid=add-transaction-dialog]").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Null(visible);
        Assert.Single(cut.FindComponents<DividendPaymentFormBody>());
        Assert.False(postCancelled);

        postResponse.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(701L) });
        await save;

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, saved);
            Assert.False(visible);
        });
        Assert.False(postCancelled);
        Assert.Equal("Dividend recorded.", messages.Current?.Text);
    }

    [Fact]
    public async Task DividendForm_WhenHoldingLoadFails_ShowsRetryableError_AndRecovers()
    {
        var holdingsAttempts = 0;
        var handler = new RecordingHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/Currency/GetAll" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new List<Currency> { DefaultCurrency.PLN, DefaultCurrency.USD })
            },
            "/api/dividends/holdings" => ++holdingsAttempts == 1
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[] { new DividendHoldingOption(42, "Alpha ETF", "ALPH", "XLON", "USD") })
                },
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<int>()) }
        });
        await using var context = CreateContext(handler);
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.InitialKind, AddTransactionKind.Dividend));

        cut.WaitForAssertion(() => Assert.Contains("Could not load holdings", cut.Markup));
        Assert.DoesNotContain("Record a trade before recording its dividend.", cut.Markup);
        Assert.True(cut.FindAll("[data-testid=add-transaction-form-dividend] button").Single(b => b.TextContent.Trim() == "Add").HasAttribute("disabled"));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Retry").ClickAsync());

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>(), s => s.Instance.Label == "Holding"));
        Assert.DoesNotContain("Could not load holdings", cut.Markup);
    }

    // One form is shown, and it is the last one: MudFocusTrap wraps Shift+Tab to the last field without skipping hidden ones.
    private static void AssertShown(IRenderedComponent<AddTransactionDialog> cut, string kind)
    {
        var forms = cut.FindAll("[data-testid^=add-transaction-form-]");
        Assert.Equal($"add-transaction-form-{kind}", Assert.Single(forms, form => !form.HasAttribute("hidden")).GetAttribute("data-testid"));
        Assert.False(forms[^1].HasAttribute("hidden"));
    }

    private static MudTextField<string> TextField<TForm>(IRenderedComponent<AddTransactionDialog> cut, string label)
        where TForm : Microsoft.AspNetCore.Components.ComponentBase
    {
        cut.WaitForAssertion(() => Assert.Single(((IRenderedComponent<Microsoft.AspNetCore.Components.IComponent>)cut.FindComponent<TForm>()).FindComponents<MudTextField<string>>(), f => f.Instance.Label == label));
        return ((IRenderedComponent<Microsoft.AspNetCore.Components.IComponent>)cut.FindComponent<TForm>()).FindComponents<MudTextField<string>>().Single(f => f.Instance.Label == label).Instance;
    }

    private static Task Select(IRenderedComponent<AddTransactionDialog> cut, string text) =>
        cut.InvokeAsync(() => cut.FindComponents<MudToggleItem<AddTransactionKind>>().Single(item => item.Instance.Text == text).Find("button, .mud-toggle-item").ClickAsync());

    private static BunitContext CreateContext(HttpMessageHandler? handler = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages();
        var http = handler is null
            ? RecordingHttpHandler.ForEntryForms().CreateClient()
            : new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new FinancialLabelHttpClient(http));
        context.Services.AddSingleton(new BondDetailsHttpClient(http));
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        context.Services.AddSingleton(new BondTransactionsHttpClient(http));
        context.Services.AddSingleton(new InvestmentTradesHttpClient(http));
        context.Services.AddSingleton(new InstrumentSearchHttpClient(http));
        context.Services.AddSingleton(new DividendPaymentHttpClient(http));
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(DateTime.UtcNow));
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        return context;
    }

    private sealed class DelayedSaveHandler(
        TaskCompletionSource postStarted,
        TaskCompletionSource<HttpResponseMessage> postResponse,
        Action onPostCancelled,
        string savePath = "/api/dividends") : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/FinancialLabel/get-count")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(0) };
            if (path == "/api/Currency/GetAll")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new List<Currency> { DefaultCurrency.PLN, DefaultCurrency.USD }) };
            if (path == "/api/dividends/holdings")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { new DividendHoldingOption(42, "Vanguard FTSE All-World", "VWCE", "XLON", "USD") }) };
            if (path == savePath && request.Method == HttpMethod.Post)
            {
                using var registration = cancellationToken.Register(onPostCancelled);
                postStarted.TrySetResult();
                return await postResponse.Task.WaitAsync(cancellationToken);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<int>()) };
        }
    }
}
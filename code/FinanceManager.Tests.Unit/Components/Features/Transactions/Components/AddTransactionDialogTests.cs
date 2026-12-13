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
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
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
        Assert.Empty(cut.FindComponents<AddCurrencyEntry>());

        await Select(cut, "Cash");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<AddCurrencyEntry>()));
        Assert.Empty(cut.FindComponents<AddBondEntry>());

        await Select(cut, "Investment");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionFormBody>()));
        Assert.Empty(cut.FindComponents<AddCurrencyEntry>());

        await Select(cut, "Dividend");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<DividendPaymentFormBody>()));
        Assert.Empty(cut.FindComponents<InvestmentTransactionFormBody>());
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
            .Add(x => x.InitialKind, AddTransactionKind.Investment)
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
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
        var saved = 0;
        bool? visible = null;
        var cut = context.Render<AddTransactionDialog>(p => p
            .Add(x => x.Visible, true)
            .Add(x => x.OnSaved, () => saved++)
            .Add(x => x.VisibleChanged, value => visible = value));

        await Select(cut, "Dividend");
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>(), s => s.Instance.Label == "Holding"));

        var datePicker = cut.FindComponent<MudDatePicker>();
        await cut.InvokeAsync(() => datePicker.Instance.DateChanged.InvokeAsync(new DateTime(2026, 9, 15)));
        var cashField = cut.FindComponents<MudNumericField<decimal?>>().Single(f => f.Instance.Label == "Cash received");
        await cut.InvokeAsync(() => cashField.Instance.ValueChanged.InvokeAsync(125.50m));
        var notesField = cut.FindComponents<MudTextField<string>>().Single(f => f.Instance.Label == "Notes (optional)");
        await cut.InvokeAsync(() => notesField.Instance.ValueChanged.InvokeAsync("Quarterly payout"));

        var saveButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save");
        Assert.False(saveButton.HasAttribute("disabled"));
        await cut.InvokeAsync(() => saveButton.Click());

        var post = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Post && r.PathAndQuery == "/api/dividends");
        var payload = JsonSerializer.Deserialize<DividendPaymentRequest>(post.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(payload);
        Assert.Equal(42, payload!.AssetListingId);
        Assert.Equal(new DateOnly(2026, 9, 15), payload.PaymentDate);
        Assert.Equal(125.50m, payload.Amount);
        Assert.Equal("USD", payload.Currency);
        Assert.Equal("Quarterly payout", payload.Notes);
        Assert.Contains(snackbar.ShownSnackbars, s => s.Message == "Dividend recorded.");
        Assert.Equal(1, saved);
        Assert.False(visible);
    }

    [Fact]
    public async Task PressingEscapeMidDividendSave_DoesNotCloseOrAbort_AndCompletesSave()
    {
        var postStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var postCancelled = false;
        using var handler = new DelayedDividendSaveHandler(postStarted, postResponse, () => postCancelled = true);
        await using var context = CreateContext(handler);
        var snackbar = context.Services.GetRequiredService<ISnackbar>();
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

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click());
        await postStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);

        Assert.True(cut.FindComponent<MudToggleGroup<AddTransactionKind>>().Instance.Disabled);
        await cut.Find("[data-testid=add-transaction-dialog]").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Null(visible);
        Assert.Single(cut.FindComponents<DividendPaymentFormBody>());
        Assert.False(postCancelled);

        postResponse.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(701L) });

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, saved);
            Assert.False(visible);
        });
        Assert.False(postCancelled);
        Assert.Contains(snackbar.ShownSnackbars, s => s.Message == "Dividend recorded.");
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
        Assert.True(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Retry").Click());

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>(), s => s.Instance.Label == "Holding"));
        Assert.DoesNotContain("Could not load holdings", cut.Markup);
    }

    private static Task Select(IRenderedComponent<AddTransactionDialog> cut, string text) =>
        cut.InvokeAsync(() => cut.FindComponents<MudToggleItem<AddTransactionKind>>().Single(item => item.Instance.Text == text).Find("button, .mud-toggle-item").Click());

    private static BunitContext CreateContext(HttpMessageHandler? handler = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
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

    private sealed class DelayedDividendSaveHandler(
        TaskCompletionSource postStarted,
        TaskCompletionSource<HttpResponseMessage> postResponse,
        Action onPostCancelled) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/Currency/GetAll")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new List<Currency> { DefaultCurrency.PLN, DefaultCurrency.USD }) };
            if (path == "/api/dividends/holdings")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { new DividendHoldingOption(42, "Vanguard FTSE All-World", "VWCE", "XLON", "USD") }) };
            if (path == "/api/dividends" && request.Method == HttpMethod.Post)
            {
                using var registration = cancellationToken.Register(onPostCancelled);
                postStarted.TrySetResult();
                return await postResponse.Task.WaitAsync(cancellationToken);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<int>()) };
        }
    }
}
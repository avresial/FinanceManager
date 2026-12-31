using Bunit;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Portfolio.Components;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Portfolio.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Portfolio.Components;

[Trait("Category", "Unit")]
public class DividendPaymentHistoryTests
{
    private static readonly Currency _pln = new(0, "PLN", "zł");

    [Fact]
    public async Task EmptyHistory_ShowsEmptyMessageAndRecordButton()
    {
        var handler = new StubHttpHandler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal)
                ? JsonResponse(new[] { new DividendHoldingOption(42, "iShares Core S&P 500", "CSPX", "XLON", "USD") })
                : request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/dividends"
                    ? JsonResponse(new DividendPaymentPage(Array.Empty<DividendPaymentDto>(), 0, 1, 20))
                    : request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal)
                        ? JsonResponse(new[] { _pln })
                        : JsonResponse(Array.Empty<DividendHoldingOption>())));

        await using var context = CreateBunitContext(handler);
        var cut = context.Render<DividendPaymentHistory>(p => p
            .Add(x => x.DefaultCurrency, "PLN"));

        Assert.Contains("No dividend payments yet.", cut.Markup);
        var recordButton = cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend");
        Assert.False(recordButton.HasAttribute("disabled"));
    }

    [Fact]
    public async Task RenderedHistory_ShowsLatestFirstWithCashReceivedAndAccessibleActions()
    {
        var later = new DividendPaymentDto(101, 42, "iShares Core S&P 500", "CSPX",
            DateOnly.FromDateTime(new DateTime(2026, 8, 1)), 120m, "USD", null);
        var earlier = new DividendPaymentDto(92, 42, "iShares Core S&P 500", "CSPX",
            DateOnly.FromDateTime(new DateTime(2026, 5, 1)), 85m, "USD", "Quarterly.");

        var handler = new StubHttpHandler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal)
                ? JsonResponse(new[] { new DividendHoldingOption(42, "iShares Core S&P 500", "CSPX", "XLON", "USD") })
                : request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/dividends"
                    ? JsonResponse(new DividendPaymentPage([later, earlier], 2, 1, 20))
                    : request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal)
                        ? JsonResponse(new[] { _pln })
                        : JsonResponse(Array.Empty<DividendHoldingOption>())));

        await using var context = CreateBunitContext(handler);
        var cut = context.Render<DividendPaymentHistory>(p => p
            .Add(x => x.DefaultCurrency, "PLN"));

        // Latest first: the August payment appears before the one in markup preceding it.
        Assert.True(cut.Markup.IndexOf("120.00 USD") < cut.Markup.IndexOf("85.00 USD"));
        Assert.Equal(2, cut.FindAll("button[aria-label^='Edit dividend']").Count);
    }

    [Fact]
    public async Task RecordingDividend_SendsAddRequestAndAddsItToHistory()
    {
        DividendPaymentRequest? capturedRequest = null;
        var handler = new StubHttpHandler(async request =>
        {
            if (request.Method == HttpMethod.Post &&
                request.RequestUri!.AbsolutePath == "/api/dividends")
            {
                capturedRequest = await JsonSerializer.DeserializeAsync<DividendPaymentRequest>(
                    await request.Content!.ReadAsStreamAsync(),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
                return JsonResponse(701L);
            }

            if (request.Method == HttpMethod.Get &&
                request.RequestUri!.AbsolutePath == "/api/dividends")
            {
                var items = new List<DividendPaymentDto>();
                if (capturedRequest is not null)
                {
                    items.Add(new DividendPaymentDto(701, capturedRequest.AssetListingId, "VWCE", "VWCE",
                        capturedRequest.PaymentDate, capturedRequest.Amount,
                        capturedRequest.Currency, capturedRequest.Notes));
                }
                return JsonResponse(new DividendPaymentPage(items, items.Count, 1, 20));
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal))
                return JsonResponse(new[] { new DividendHoldingOption(42, "Vanguard FTSE All-World", "VWCE", "XLON", "USD") });

            if (request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal))
                return JsonResponse(new[] { _pln, new Currency(1, "USD", "$") });

            return JsonResponse(Array.Empty<DividendHoldingOption>());
        });

        await using var context = CreateBunitContext(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var syncCount = CountAccountSyncs(context);
        var cut = context.Render<DividendPaymentHistory>(p => p
            .Add(x => x.DefaultCurrency, "PLN"));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend").Click());
        // The trap holds the focus on touch devices, so it must lie inside the dialog that listens for Escape.
        Assert.NotNull(cut.Find("[role=dialog] .mud-focus-trap"));

        // The payout currency is explicitly selectable independently of the listing.
        var holdingSelect = cut.FindComponents<MudSelect<long>>()
            .Single(s => s.Instance.Label == "Holding");
        await cut.InvokeAsync(() => holdingSelect.Instance.ValueChanged.InvokeAsync(42));

        var currencySelect = cut.FindComponents<MudSelect<string>>().Single(s => s.Instance.Label == "Payout currency");
        await cut.InvokeAsync(() => currencySelect.Instance.ValueChanged.InvokeAsync("PLN"));

        var cashField = cut.FindComponents<MudNumericField<decimal?>>()
            .Single(f => f.Instance.Label == "Cash received");
        await cut.InvokeAsync(() => cashField.Instance.ValueChanged.InvokeAsync(150m));

        var saveButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add");
        Assert.False(saveButton.HasAttribute("disabled"));
        await cut.InvokeAsync(() => saveButton.Click());

        cut.WaitForAssertion(() => Assert.Contains("150.00 PLN", cut.Markup));
        Assert.DoesNotContain("role=\"dialog\"", cut.Markup);

        Assert.NotNull(capturedRequest);
        Assert.Equal(42, capturedRequest!.AssetListingId);
        Assert.Equal(150m, capturedRequest.Amount);
        Assert.Equal("PLN", capturedRequest.Currency);

        Assert.Equal("Dividend recorded.", messages.Current?.Text);
        Assert.Equal(1, syncCount());
    }

    [Fact]
    public async Task ServerRejectedSave_KeepsErrorVisibleAndModalOpenWithoutReload()
    {
        var handler = new StubHttpHandler(request => Task.FromResult(
            request.Method == HttpMethod.Post &&
                request.RequestUri!.AbsolutePath == "/api/dividends"
                ? BadResponse("The note exceeds the maximum length.")
                : request.Method == HttpMethod.Get &&
                    request.RequestUri!.AbsolutePath == "/api/dividends"
                    ? JsonResponse(new DividendPaymentPage(Array.Empty<DividendPaymentDto>(), 0, 1, 20))
                    : request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal)
                        ? JsonResponse(new[] { new DividendHoldingOption(42, "Vanguard FTSE All-World", "VWCE", "XLON", "USD") })
                        : request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal)
                            ? JsonResponse(new[] { _pln })
                            : JsonResponse(Array.Empty<DividendHoldingOption>())));

        await using var context = CreateBunitContext(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = context.Render<DividendPaymentHistory>(p => p
            .Add(x => x.DefaultCurrency, "PLN"));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend").Click());

        var holdingSelect = cut.FindComponents<MudSelect<long>>()
            .Single(s => s.Instance.Label == "Holding");
        await cut.InvokeAsync(() => holdingSelect.Instance.ValueChanged.InvokeAsync(42));

        var cashField = cut.FindComponents<MudNumericField<decimal?>>()
            .Single(f => f.Instance.Label == "Cash received");
        await cut.InvokeAsync(() => cashField.Instance.ValueChanged.InvokeAsync(100m));

        // Exercise a server rejection while preserving the entered form.
        var notesField = cut.FindComponent<MudTextField<string>>().Instance;
        await cut.InvokeAsync(() => notesField.ValueChanged.InvokeAsync("Rejected note"));
        await cut.InvokeAsync(() => cut.FindComponent<MudDatePicker>().Instance.DateChanged.InvokeAsync(new DateTime(2026, 9, 1)));

        var saveButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add");
        Assert.False(saveButton.HasAttribute("disabled"));
        await cut.InvokeAsync(() => saveButton.Click());

        cut.WaitForAssertion(() => Assert.Contains("The note exceeds the maximum length.", cut.Markup));
        Assert.Equal("The note exceeds the maximum length.", messages.Current?.Text);
        // A rejected save keeps the modal open and adds no new payment row to history.
        Assert.DoesNotContain("100.00 USD", cut.Markup);
        var cancelButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Cancel");
        Assert.False(cancelButton.HasAttribute("disabled"));
    }

    [Fact]
    public async Task EditingDividend_SendsUpdateRequestAndReflectsNewValuesInHistory()
    {
        DividendPaymentRequest? capturedRequest = null;
        var original = new DividendPaymentDto(92, 42, "VWCE", "VWCE",
            DateOnly.FromDateTime(new DateTime(2026, 5, 1)), 85m, "USD", null);

        var handler = new StubHttpHandler(async request =>
        {
            if (request.Method == HttpMethod.Put &&
                request.RequestUri!.AbsolutePath == "/api/dividends/92")
            {
                capturedRequest = await JsonSerializer.DeserializeAsync<DividendPaymentRequest>(
                    await request.Content!.ReadAsStreamAsync(),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
                return new(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Get &&
                request.RequestUri!.AbsolutePath == "/api/dividends")
            {
                var item = capturedRequest is not null
                    ? new DividendPaymentDto(92, capturedRequest.AssetListingId, "VWCE", "VWCE",
                        capturedRequest.PaymentDate, capturedRequest.Amount,
                        capturedRequest.Currency, capturedRequest.Notes)
                    : original;
                return JsonResponse(new DividendPaymentPage([item], 1, 1, 20, new(2026, item.Amount * 4, "PLN", 0)));
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal))
                return JsonResponse(Array.Empty<DividendHoldingOption>());

            if (request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal))
                return JsonResponse(new[] { _pln, new Currency(1, "USD", "$") });

            return JsonResponse(Array.Empty<DividendHoldingOption>());
        });

        await using var context = CreateBunitContext(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var syncCount = CountAccountSyncs(context);
        var cut = context.Render<DividendPaymentHistory>(p => p
            .Add(x => x.DefaultCurrency, "PLN"));

        cut.WaitForAssertion(() => Assert.Contains("85.00 USD", cut.Markup));

        await cut.InvokeAsync(() => cut.Find("button[aria-label^='Edit dividend']").Click());

        var cashField = cut.FindComponents<MudNumericField<decimal?>>()
            .Single(f => f.Instance.Label == "Cash received");
        await cut.InvokeAsync(() => cashField.Instance.ValueChanged.InvokeAsync(200m));

        var dateField = cut.FindComponent<MudDatePicker>().Instance;
        await cut.InvokeAsync(() => dateField.DateChanged.InvokeAsync(new DateTime(2026, 9, 1)));

        var saveButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save");
        Assert.False(saveButton.HasAttribute("disabled"));
        await cut.InvokeAsync(() => saveButton.Click());

        cut.WaitForAssertion(() => Assert.Contains("200.00 USD", cut.Markup));

        Assert.NotNull(capturedRequest);
        Assert.Equal(42, capturedRequest!.AssetListingId);
        Assert.Contains("800.00 PLN", cut.Find(".dividend-total").TextContent);
        Assert.Equal(200m, capturedRequest.Amount);
        Assert.Equal(new DateTime(2026, 9, 1), capturedRequest.PaymentDate.ToDateTime(TimeOnly.MinValue));

        Assert.Equal("Dividend updated.", messages.Current?.Text);
        Assert.Equal(1, syncCount());
    }

    [Fact]
    public async Task ConfirmingDelete_RemovesPaymentFromHistory()
    {
        var original = new DividendPaymentDto(92, 42, "VWCE", "VWCE",
            DateOnly.FromDateTime(new DateTime(2026, 5, 1)), 85m, "USD", null);

        var clock = new ManualTimeProvider();
        var deleted = false;
        var handler = new StubHttpHandler(async request =>
        {
            if (request.Method == HttpMethod.Delete &&
                request.RequestUri!.AbsolutePath == "/api/dividends/92")
            {
                deleted = true;
                return new(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Get &&
                request.RequestUri!.AbsolutePath == "/api/dividends")
                return JsonResponse(new DividendPaymentPage(
                    deleted ? Array.Empty<DividendPaymentDto>() : [original], deleted ? 0 : 1, 1, 20, new(2026, deleted ? 0 : 340, "PLN", 0)));

            if (request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal))
                return JsonResponse(Array.Empty<DividendHoldingOption>());

            if (request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal))
                return JsonResponse(new[] { _pln, new Currency(1, "USD", "$") });

            return JsonResponse(Array.Empty<DividendHoldingOption>());
        });

        await using var context = CreateBunitContext(handler, clock);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var syncCount = CountAccountSyncs(context);
        var cut = context.Render<DividendPaymentHistory>(p => p
            .Add(x => x.DefaultCurrency, "PLN"));

        cut.WaitForAssertion(() => Assert.Contains("85.00 USD", cut.Markup));

        await cut.InvokeAsync(() => cut.Find("button[aria-label^='Edit dividend']").Click());
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Delete").Click());
        Assert.NotNull(cut.Find("[role=dialog]"));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Confirm delete").Click());

        cut.WaitForAssertion(() => Assert.DoesNotContain("85.00 USD", cut.Markup));
        Assert.Equal("VWCE dividend deleted.", messages.Current?.Text);
        Assert.False(deleted);
        Assert.Equal(0, syncCount());

        clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.Equal(1, syncCount()));
        Assert.True(deleted);
        cut.WaitForAssertion(() => Assert.Equal("0.00 PLN", cut.Find(".dividend-total strong").TextContent));
        Mock.Get(context.Services.GetRequiredService<ISnapshotService>()).Verify(s => s.SetAsync("dividend-payments:v1:7:PLN",
            It.Is<PortfolioCardSnapshot<DividendPaymentPage>>(x => x.Model.Items.Count == 0 && x.Model.YearTotal!.Amount == 0)), Times.Once);
        Assert.DoesNotContain("85.00 USD", cut.Markup);
    }

    [Fact]
    public async Task UndoingADelete_BringsThePaymentBack_AndSendsNothing()
    {
        var clock = new ManualTimeProvider();
        var original = new DividendPaymentDto(92, 42, "VWCE", "VWCE",
            DateOnly.FromDateTime(new DateTime(2026, 5, 1)), 85m, "USD", null);

        var deletes = 0;
        var handler = new StubHttpHandler(request => Task.FromResult(
            request.Method == HttpMethod.Delete && Interlocked.Increment(ref deletes) > 0
                ? new(HttpStatusCode.NoContent)
                : request.Method == HttpMethod.Get &&
                    request.RequestUri!.AbsolutePath == "/api/dividends"
                    ? JsonResponse(new DividendPaymentPage([original], 1, 1, 20))
                    : request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal)
                        ? JsonResponse(Array.Empty<DividendHoldingOption>())
                        : request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal)
                            ? JsonResponse(new[] { _pln })
                            : JsonResponse(Array.Empty<DividendHoldingOption>())));

        await using var context = CreateBunitContext(handler, clock);
        var cut = context.Render<DividendPaymentHistory>(p => p
            .Add(x => x.DefaultCurrency, "PLN"));

        cut.WaitForAssertion(() => Assert.Contains("85.00 USD", cut.Markup));

        await cut.InvokeAsync(() => cut.Find("button[aria-label^='Edit dividend']").Click());
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Delete").Click());
        Assert.NotNull(cut.Find("[role=dialog]"));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Confirm delete").Click());
        cut.WaitForAssertion(() => Assert.DoesNotContain("85.00 USD", cut.Markup));

        await cut.InvokeAsync(context.Services.GetRequiredService<StatusMessages>().PressAsync);

        cut.WaitForAssertion(() => Assert.Contains("85.00 USD", cut.Markup));
        clock.Advance(StatusMessagesSetup.UndoTime);
        Assert.Equal(0, deletes);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, null)]
    [InlineData(HttpStatusCode.InternalServerError, "VWCE dividend was not deleted. The server could not do it.")]
    public async Task ARefusedDelete_IsOnlyTold_WhenThePaymentIsStillThere(HttpStatusCode status, string? expected)
    {
        var clock = new ManualTimeProvider();
        var original = new DividendPaymentDto(92, 42, "VWCE", "VWCE", new DateOnly(2026, 5, 1), 85m, "USD", null);
        var handler = new StubHttpHandler(request => Task.FromResult(
            request.Method == HttpMethod.Delete ? new(status)
            : request.RequestUri!.AbsolutePath == "/api/dividends" ? JsonResponse(new DividendPaymentPage([original], 1, 1, 20))
            : request.RequestUri!.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal) ? JsonResponse(new[] { _pln })
            : JsonResponse(Array.Empty<DividendHoldingOption>())));
        await using var context = CreateBunitContext(handler, clock);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = context.Render<DividendPaymentHistory>(p => p.Add(x => x.DefaultCurrency, "PLN"));
        cut.WaitForAssertion(() => Assert.Contains("85.00 USD", cut.Markup));
        await cut.InvokeAsync(() => cut.Find("button[aria-label^='Edit dividend']").Click());
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Delete").Click());
        Assert.NotNull(cut.Find("[role=dialog]"));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Confirm delete").Click());

        clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.Equal(expected is not null, cut.Markup.Contains("85.00 USD", StringComparison.Ordinal)));
        Assert.Equal(expected, messages.Current?.Text);
    }

    [Fact]
    public async Task LoadOlderPayments_RequestsNextPageAndAppendsRows()
    {
        var requestedPages = new List<string>();
        var handler = new StubHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Currency/GetAll", StringComparison.Ordinal)) return Task.FromResult(JsonResponse(new[] { _pln }));
            if (path.EndsWith("/holdings", StringComparison.Ordinal)) return Task.FromResult(JsonResponse(Array.Empty<DividendHoldingOption>()));
            var second = request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal);
            requestedPages.Add(request.RequestUri.Query);
            return Task.FromResult(JsonResponse(new DividendPaymentPage(
                [new(second ? 1 : 2, 42, second ? "Older fund" : "Latest fund", "FUND", new(2020, 1, 1), 5, "PLN", null)], 21, second ? 2 : 1, 20)));
        });
        await using var context = CreateBunitContext(handler);
        var cut = context.Render<DividendPaymentHistory>();
        cut.WaitForAssertion(() => Assert.Contains("Latest fund", cut.Markup));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(x => x.TextContent.Trim() == "Load older payments").Click());
        cut.WaitForAssertion(() => Assert.Contains("Older fund", cut.Markup));
        Assert.Contains("Latest fund", cut.Markup);
        Assert.Equal(2, requestedPages.Count);
        Assert.Contains("page=2", requestedPages[1]);
        Assert.DoesNotContain("Load older payments", cut.Markup);
    }

    [Fact]
    public async Task LoadingThenFailure_OffersTryAgainAndReplacesErrorWithEmptyPage()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var attempts = 0;
        var handler = new StubHttpHandler(_ => ++attempts == 1 ? pending.Task
            : Task.FromResult(JsonResponse(new DividendPaymentPage([], 0, 1, 20))));
        await using var context = CreateBunitContext(handler);
        var cut = context.Render<DividendPaymentHistory>();
        Assert.Contains("Loading dividend payments", cut.Markup);
        pending.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        cut.WaitForAssertion(() => Assert.Contains("Could not load dividend payments", cut.Markup));
        Assert.DoesNotContain("No dividend payments yet", cut.Markup);
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Try again").Click());
        cut.WaitForAssertion(() => Assert.Contains("No dividend payments yet", cut.Markup));
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData("0.00000001", "0.00000001 USD")]
    [InlineData("12.34567890", "12.3456789 USD")]
    [InlineData("1234.5", "1,234.50 USD")]
    public async Task History_PreservesSignificantPaymentPrecision(string amount, string expected)
    {
        var payment = new DividendPaymentDto(1, 42, "Fund", "FUND", new(2020, 1, 1), decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), "USD", null);
        var handler = new StubHttpHandler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal)
                ? JsonResponse(Array.Empty<DividendHoldingOption>())
                : request.RequestUri.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal)
                    ? JsonResponse(new[] { _pln })
                    : JsonResponse(new DividendPaymentPage([payment], 1, 1, 20))));
        await using var context = CreateBunitContext(handler);
        var cut = context.Render<DividendPaymentHistory>();
        cut.WaitForAssertion(() => Assert.Contains(expected, cut.Markup));
    }

    [Fact]
    public async Task RecordDialog_PreselectsTheFirstHoldingAndItsCurrency_AndStartsWithAnEmptyAmount()
    {
        await using var context = CreateBunitContext(HoldingsHandler());
        var cut = context.Render<DividendPaymentHistory>(p => p.Add(x => x.DefaultCurrency, "PLN"));
        cut.WaitForAssertion(() => Assert.Contains("No dividend payments yet.", cut.Markup));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend").Click());

        Assert.Equal("Alpha ETF (ALPH)", ShownValue(cut.FindComponents<MudSelect<long>>().Single(s => s.Instance.Label == "Holding")));
        Assert.Equal("USD", ShownValue(cut.FindComponents<MudSelect<string>>().Single(s => s.Instance.Label == "Payout currency")));
        Assert.Equal(string.Empty, ShownValue(cut.FindComponents<MudNumericField<decimal?>>().Single(f => f.Instance.Label == "Cash received")));
        Assert.True(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").HasAttribute("disabled"));
    }

    [Fact]
    public async Task RecordDialog_CurrencyFollowsTheHolding_UntilTheUserPicksOne()
    {
        await using var context = CreateBunitContext(HoldingsHandler());
        var cut = context.Render<DividendPaymentHistory>(p => p.Add(x => x.DefaultCurrency, "PLN"));
        cut.WaitForAssertion(() => Assert.Contains("No dividend payments yet.", cut.Markup));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend").Click());
        string Currency() => ShownValue(cut.FindComponents<MudSelect<string>>().Single(s => s.Instance.Label == "Payout currency"));
        var holding = cut.FindComponents<MudSelect<long>>().Single(s => s.Instance.Label == "Holding");

        await cut.InvokeAsync(() => holding.Instance.ValueChanged.InvokeAsync(42));
        Assert.Equal("PLN", Currency());

        await cut.InvokeAsync(() => cut.FindComponents<MudSelect<string>>().Single(s => s.Instance.Label == "Payout currency").Instance.ValueChanged.InvokeAsync("USD"));
        await cut.InvokeAsync(() => holding.Instance.ValueChanged.InvokeAsync(42));
        Assert.Equal("USD", Currency());
    }

    [Fact]
    public async Task RecordDialog_FallsBackToTheDisplayCurrency_WhenTheHoldingCurrencyIsUnknown()
    {
        var handler = HoldingsHandler(new DividendHoldingOption(43, "No currency fund", "NOCUR", null, null));
        await using var context = CreateBunitContext(handler);
        var cut = context.Render<DividendPaymentHistory>(p => p.Add(x => x.DefaultCurrency, "PLN"));
        cut.WaitForAssertion(() => Assert.Contains("No dividend payments yet.", cut.Markup));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend").Click());

        await cut.InvokeAsync(() => cut.FindComponents<MudSelect<long>>().Single(s => s.Instance.Label == "Holding").Instance.ValueChanged.InvokeAsync(43));

        Assert.Equal("PLN", ShownValue(cut.FindComponents<MudSelect<string>>().Single(s => s.Instance.Label == "Payout currency")));
    }

    [Fact]
    public async Task RecordDialog_ClosesOnEscape()
    {
        await using var context = CreateBunitContext(HoldingsHandler());
        var cut = context.Render<DividendPaymentHistory>(p => p.Add(x => x.DefaultCurrency, "PLN"));
        cut.WaitForAssertion(() => Assert.Contains("No dividend payments yet.", cut.Markup));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend").Click());
        Assert.Contains("role=\"dialog\"", cut.Markup);

        await cut.InvokeAsync(() => cut.Find("[role=dialog]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }));

        Assert.DoesNotContain("role=\"dialog\"", cut.Markup);
    }

    [Fact]
    public async Task RecordDialog_FocusesCashReceivedNotTheHoldingSelect_AndReturnsFocusToTheRecordButtonOnClose()
    {
        await using var context = CreateBunitContext(HoldingsHandler());
        var cut = context.Render<DividendPaymentHistory>(p => p.Add(x => x.DefaultCurrency, "PLN"));
        cut.WaitForAssertion(() => Assert.Contains("No dividend payments yet.", cut.Markup));
        var recordButton = cut.FindAll("button").Single(b => b.GetAttribute("aria-label") == "Record dividend");

        await cut.InvokeAsync(() => recordButton.Click());
        var opened = FocusedElementIds(context);
        var initialField = Assert.Single(cut.FindAll("[data-initial-focus]"));
        var cashInput = cut.FindComponents<MudNumericField<decimal?>>().Single(f => f.Instance.Label == "Cash received").Find("input");
        var holdingInput = cut.FindComponents<MudSelect<long>>().Single(s => s.Instance.Label == "Holding").Find("input");
        await cut.InvokeAsync(() => cut.Find("[role=dialog]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }));
        var closed = FocusedElementIds(context);

        // Opening focuses the field the user fills (the long Holding name would scroll to its end on a phone).
        Assert.Equal(cashInput.OuterHtml, initialField.OuterHtml);
        Assert.Single(context.JSInterop.Invocations, i => i.Identifier == "financeManager.focusInitialField");
        // The trap holds the focus until then, and on touch devices, where the field waits for a tap.
        Assert.Single(opened);
        Assert.NotEqual(holdingInput.GetAttribute("blazor:elementreference"), opened[0]);
        // Closing hands focus back to the Record button.
        Assert.Equal(2, closed.Count);
        // The second focus targets the Record button: it is neither the Cash received input nor the Holding select.
        Assert.NotEqual(opened[0], closed[1]);
        Assert.NotEqual(holdingInput.GetAttribute("blazor:elementreference"), closed[1]);
    }

    private static List<string> FocusedElementIds(BunitContext context) => [.. context.JSInterop.Invocations
        .Where(i => i.Identifier == "Blazor._internal.domWrapper.focus")
        .Select(i => ((Microsoft.AspNetCore.Components.ElementReference)i.Arguments[0]!).Id)];

    [Fact]
    public async Task Header_UsesServerTotalEvenWithMorePagesAndReportsOmissions()
    {
        DividendPaymentDto[] payments =
        [
            new(1, 41, "Fund", "FUND", new(2026, 1, 1), 10m, "USD", null),
            new(2, 41, "Fund", "FUND", new(2026, 2, 1), 5.5m, "USD", null),
            new(3, 42, "Other", "OTH", new(2026, 3, 1), 7m, "PLN", null)
        ];
        var handler = new StubHttpHandler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal) ? JsonResponse(Array.Empty<DividendHoldingOption>())
            : request.RequestUri.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal) ? JsonResponse(new[] { _pln })
            : JsonResponse(new DividendPaymentPage(payments, 33, 1, 20, new(2026, 105, "PLN", 1)))));
        await using var context = CreateBunitContext(handler);

        var cut = context.Render<DividendPaymentHistory>();

        cut.WaitForAssertion(() => Assert.Contains("105.00 PLN", cut.Find(".dividend-total").TextContent));
        Assert.Contains("1 payment excluded", cut.Markup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Snapshot_OnlyPaintsMatchingYearAndAlwaysRefreshes(bool current)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        await using var context = CreateBunitContext(new StubHttpHandler(_ => pending.Task));
        var snapshots = Mock.Get(context.Services.GetRequiredService<ISnapshotService>());
        const string key = "dividend-payments:v1:7:PLN";
        var year = DateTime.UtcNow.Year;
        snapshots.Setup(s => s.GetAsync<PortfolioCardSnapshot<DividendPaymentPage>>(key)).ReturnsAsync(new PortfolioCardSnapshot<DividendPaymentPage>
        {
            Scope = key,
            Model = new([], 0, 1, 20, new(year - (current ? 0 : 1), 200, "PLN", 0))
        });
        var cut = context.Render<DividendPaymentHistory>(p => p.Add(x => x.DefaultCurrency, "PLN"));
        Assert.Equal(current, cut.Markup.Contains("200.00 PLN", StringComparison.Ordinal));
        pending.SetResult(JsonResponse(new DividendPaymentPage([], 0, 1, 20, new(year, 0, "PLN", 0))));
        cut.WaitForAssertion(() => Assert.Equal("0.00 PLN", cut.Find(".dividend-total strong").TextContent));
        cut.WaitForAssertion(() => snapshots.Verify(s => s.SetAsync(key, It.Is<PortfolioCardSnapshot<DividendPaymentPage>>(x => x.Model.YearTotal!.Amount == 0)), Times.Once));
    }

    private static StubHttpHandler HoldingsHandler(params DividendHoldingOption[] extra) => new(request => Task.FromResult(
        request.RequestUri!.AbsolutePath.EndsWith("/holdings", StringComparison.Ordinal)
            ? JsonResponse(new[]
            {
                new DividendHoldingOption(41, "Alpha ETF", "ALPH", "XLON", "USD"),
                new DividendHoldingOption(42, "Beta ETF", "BETA", "XWAR", "PLN")
            }.Concat(extra))
            : request.RequestUri.AbsolutePath.EndsWith("/Currency/GetAll", StringComparison.Ordinal)
                ? JsonResponse(new[] { _pln, new Currency(1, "USD", "$") })
                : JsonResponse(new DividendPaymentPage([], 0, 1, 20))));

    // What the user reads in the field: the text of the component's input.
    private static string ShownValue<T>(IRenderedComponent<T> field) where T : Microsoft.AspNetCore.Components.IComponent =>
        field.Find("input").GetAttribute("value") ?? string.Empty;

    private static Func<int> CountAccountSyncs(BunitContext context)
    {
        var count = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => count++;
        return () => count;
    }

    private static BunitContext CreateBunitContext(HttpMessageHandler handler, ManualTimeProvider? clock = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages(clock);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://localhost/") };
        context.Services.AddSingleton(new DividendPaymentHttpClient(httpClient));
        context.Services.AddSingleton(new CurrencyHttpClient(httpClient));
        var login = new Mock<ILoginService>();
        login.Setup(s => s.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 7, UserName = "owner", Password = "", UserRole = UserRole.User });
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(Mock.Of<ISnapshotService>());
        context.Services.AddSingleton<ISnapshotRefreshCoordinator, SnapshotRefreshCoordinator>();
        context.Services.AddSingleton<TransactionsSnapshotStore>();
        context.Services.AddSingleton<ITransactionsChangedHandler>(s => s.GetRequiredService<TransactionsSnapshotStore>());
        context.Services.AddSingleton<TransactionDataSynchronizationService>();

        context.Services.AddSingleton<ILogger<DividendPaymentHistory>>(NullLogger<DividendPaymentHistory>.Instance);
        return context;
    }

    private static HttpResponseMessage JsonResponse<T>(T payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage BadResponse(string detail) =>
        new(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { detail }), System.Text.Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request);
    }
}
using Bunit;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Contracts.Transactions;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

[Trait("Category", "Unit")]
public class TransactionsExportDialogTests
{
    private static readonly DateTime _start = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2026, 3, 15, 12, 0, 0, DateTimeKind.Utc);
    // Entries all around the page range, so the defaults are kept as they are.
    private static readonly TransactionEntryDateRangeDto _wideRange = new(new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc), new(2026, 5, 20, 12, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task StartsOnThePassedCurrencyAndRange()
    {
        await using var context = CreateContext(new HttpResponseMessage(HttpStatusCode.OK));

        var cut = Open(context, TransactionKind.Cash, "USD");

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("input"), input => input.GetAttribute("value") == DefaultCurrency.USD.ShortName));
        var pickers = cut.FindComponents<MudDatePicker>();
        Assert.Equal([_start.Date, _end.Date], pickers.Select(picker => picker.Instance.Date));
    }

    [Fact]
    public async Task CashExport_RequestsTheLocalDaysAsUtc_AndDownloadsTheFile()
    {
        var bytes = "\uFEFFa;café"u8.ToArray();
        var csv = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        csv.Content.Headers.ContentDisposition = new("attachment") { FileName = "cash-usd.csv" };
        var handler = CreateHandler(csv);
        await using var context = CreateContext(handler);
        var download = context.JSInterop.SetupVoid("financeManager.downloadFileFromBytes", _ => true);
        var cut = Open(context, TransactionKind.Cash, "USD");
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-submit]").HasAttribute("disabled")));

        await cut.InvokeAsync(() => cut.Find("[data-testid=export-submit]").ClickAsync());

        var (startUtc, endUtc) = DateRangeHelper.LocalDaysToUtc(_start, _end);
        var request = Assert.Single(handler.Requests, r => r.PathAndQuery.StartsWith("/api/transactions/cash/export?", StringComparison.Ordinal));
        Assert.Contains($"currencyId={DefaultCurrency.USD.Id}", request.PathAndQuery);
        Assert.Contains(Uri.EscapeDataString(startUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture)), request.PathAndQuery);
        Assert.Contains(Uri.EscapeDataString(endUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture)), request.PathAndQuery);
        // Named from the days the user picked, not from the UTC bounds the server used.
        var arguments = Assert.Single(download.Invocations).Arguments;
        Assert.Equal("cash-usd-20260301-20260315.csv", arguments[0]);
        Assert.Equal("text/csv", arguments[1]);
        Assert.Equal(bytes, Assert.IsType<byte[]>(arguments[2]));
    }

    [Fact]
    public async Task BondExport_RequestsTheBondRoute_AndNamesTheFileFromThePickedDays()
    {
        var bytes = "a;café"u8.ToArray();
        var csv = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        var handler = CreateHandler(csv, [Bond(5)]);
        await using var context = CreateContext(handler);
        var download = context.JSInterop.SetupVoid("financeManager.downloadFileFromBytes", _ => true);
        var cut = Open(context, TransactionKind.Bond, null);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-submit]").HasAttribute("disabled")));

        await cut.InvokeAsync(() => cut.Find("[data-testid=export-submit]").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.PathAndQuery.StartsWith("/api/transactions/bonds/export?", StringComparison.Ordinal));
        Assert.Contains("bondDetailsId=5", request.PathAndQuery);
        var arguments = Assert.Single(download.Invocations).Arguments;
        Assert.Equal("bond-5-20260301-20260315.csv", arguments[0]);
        Assert.Equal("text/csv", arguments[1]);
        Assert.Equal(bytes, Assert.IsType<byte[]>(arguments[2]));
    }

    [Fact]
    public async Task ANonHttpFailure_ShowsAGenericMessage_NotTheExceptionText()
    {
        var csv = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("a;b"u8.ToArray()) };
        await using var context = CreateContext(csv);
        context.JSInterop.SetupVoid("financeManager.downloadFileFromBytes", _ => true).SetException(new InvalidOperationException("js interop internals"));
        var cut = Open(context, TransactionKind.Cash, null);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-submit]").HasAttribute("disabled")));

        await cut.InvokeAsync(() => cut.Find("[data-testid=export-submit]").ClickAsync());

        Assert.Equal("Could not export the transactions.", cut.Find("[data-testid=export-message]").TextContent);
    }

    [Fact]
    public async Task AnEmptyFile_ShowsNothingToExport_AndDownloadsNothing()
    {
        var handler = CreateHandler(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) });
        await using var context = CreateContext(handler);
        var cut = Open(context, TransactionKind.Cash, null);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-submit]").HasAttribute("disabled")));

        await cut.InvokeAsync(() => cut.Find("[data-testid=export-submit]").ClickAsync());

        Assert.Contains("Nothing to export", cut.Find("[data-testid=export-message]").TextContent);
        Assert.DoesNotContain(context.JSInterop.Invocations, call => call.Identifier == "financeManager.downloadFileFromBytes");
    }

    [Fact]
    public async Task AFailedExport_ShowsTheServersMessage_AndKeepsTheDialogOpen()
    {
        var handler = CreateHandler(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("\"Start must be on or before end.\"") });
        await using var context = CreateContext(handler);
        var closed = false;
        var cut = Open(context, TransactionKind.Cash, null, onClose: () => closed = true);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-submit]").HasAttribute("disabled")));

        await cut.InvokeAsync(() => cut.Find("[data-testid=export-submit]").ClickAsync());

        Assert.Equal("Start must be on or before end.", cut.Find("[data-testid=export-message]").TextContent);
        Assert.False(closed);
    }

    [Fact]
    public async Task ShowsTheAvailableRange_AndBoundsThePickersToIt()
    {
        var handler = CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), range: _ => _wideRange);
        await using var context = CreateContext(handler);

        var cut = Open(context, TransactionKind.Cash, "USD");

        var (first, last) = (LocalDay(_wideRange.FirstPostingDate), LocalDay(_wideRange.LastPostingDate));
        cut.WaitForAssertion(() => Assert.Equal($"Available range: {DateFormatter.FormatRange(first, last)}", cut.Find("[data-testid=export-available-range]").TextContent.Trim()));
        Assert.Contains(handler.Requests, r => r.PathAndQuery == $"/api/transactions/cash/export/range?currencyId={DefaultCurrency.USD.Id}");
        Assert.All(cut.FindComponents<MudDatePicker>(), picker =>
        {
            Assert.Equal(first, picker.Instance.MinDate);
            Assert.Equal(last, picker.Instance.MaxDate);
        });
        Assert.False(cut.Find("[data-testid=export-all]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task APageRangeOverlappingTheEntries_IsTrimmedToThem()
    {
        TransactionEntryDateRangeDto range = new(new(2026, 3, 5, 12, 0, 0, DateTimeKind.Utc), new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc));
        await using var context = CreateContext(CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), range: _ => range));

        var cut = Open(context, TransactionKind.Cash, null);

        cut.WaitForAssertion(() => Assert.Equal(
            [LocalDay(range.FirstPostingDate), LocalDay(range.LastPostingDate)],
            cut.FindComponents<MudDatePicker>().Select(picker => picker.Instance.Date)));
    }

    [Fact]
    public async Task APageRangeMissingTheEntries_StartsOnAllOfThem()
    {
        TransactionEntryDateRangeDto range = new(new(2025, 1, 2, 12, 0, 0, DateTimeKind.Utc), new(2025, 2, 3, 12, 0, 0, DateTimeKind.Utc));
        await using var context = CreateContext(CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), range: _ => range));

        var cut = Open(context, TransactionKind.Cash, null);

        cut.WaitForAssertion(() => Assert.Equal(
            [LocalDay(range.FirstPostingDate), LocalDay(range.LastPostingDate)],
            cut.FindComponents<MudDatePicker>().Select(picker => picker.Instance.Date)));
    }

    [Fact]
    public async Task ExportAll_RequestsEveryDayOfTheAvailableRange_AndNamesTheFileFromThem()
    {
        var csv = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("a;b"u8.ToArray()) };
        var handler = CreateHandler(csv, range: _ => _wideRange);
        await using var context = CreateContext(handler);
        var download = context.JSInterop.SetupVoid("financeManager.downloadFileFromBytes", _ => true);
        var cut = Open(context, TransactionKind.Cash, "USD");
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-all]").HasAttribute("disabled")));

        await cut.InvokeAsync(() => cut.Find("[data-testid=export-all]").ClickAsync());

        var (first, last) = (LocalDay(_wideRange.FirstPostingDate), LocalDay(_wideRange.LastPostingDate));
        var (startUtc, endUtc) = DateRangeHelper.LocalDaysToUtc(first, last);
        var request = Assert.Single(handler.Requests, r => r.PathAndQuery.StartsWith("/api/transactions/cash/export?", StringComparison.Ordinal));
        Assert.Contains(Uri.EscapeDataString(startUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture)), request.PathAndQuery);
        Assert.Contains(Uri.EscapeDataString(endUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture)), request.PathAndQuery);
        Assert.Equal($"cash-usd-{first:yyyyMMdd}-{last:yyyyMMdd}.csv", Assert.Single(download.Invocations).Arguments[0]);
    }

    [Fact]
    public async Task ASelectionWithoutEntries_SaysSo_AndDisablesBothExports()
    {
        await using var context = CreateContext(CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), range: _ => null));

        var cut = Open(context, TransactionKind.Cash, null);

        cut.WaitForAssertion(() => Assert.Equal("This currency has no entries available to export.", cut.Find("[data-testid=export-no-entries]").TextContent.Trim()));
        Assert.True(cut.Find("[data-testid=export-submit]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=export-all]").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("[data-testid=export-available-range]"));
    }

    [Fact]
    public async Task SwitchingToBond_LoadsThatBondsRange()
    {
        var handler = CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), [Bond(5)],
            range: path => path.StartsWith("/api/transactions/cash/", StringComparison.Ordinal) ? _wideRange : null);
        await using var context = CreateContext(handler);
        var cut = Open(context, TransactionKind.Cash, null);
        cut.WaitForElement("[data-testid=export-available-range]");

        await cut.InvokeAsync(() => cut.FindComponent<MudToggleGroup<TransactionKind>>().Instance.ValueChanged.InvokeAsync(TransactionKind.Bond));

        cut.WaitForAssertion(() => Assert.Equal("This bond has no entries available to export.", cut.Find("[data-testid=export-no-entries]").TextContent.Trim()));
        Assert.Contains(handler.Requests, r => r.PathAndQuery == "/api/transactions/bonds/export/range?bondDetailsId=5");
        Assert.Empty(cut.FindAll("[data-testid=export-available-range]"));
    }

    [Fact]
    public async Task AReversedRange_AsksForAValidRange_AndDisablesExport()
    {
        await using var context = CreateContext(CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), range: _ => _wideRange));

        var cut = Open(context, TransactionKind.Cash, null, start: _end, end: _start);

        cut.WaitForAssertion(() => Assert.Equal("Please provide a valid date range.", cut.Find("[data-testid=export-invalid-range]").TextContent.Trim()));
        Assert.True(cut.Find("[data-testid=export-submit]").HasAttribute("disabled"));
        Assert.False(cut.Find("[data-testid=export-all]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AFailedRangeRead_LeavesThePickersUnbounded_AndTheDatedExportAvailable()
    {
        await using var context = CreateContext(CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), rangeFails: true));

        var cut = Open(context, TransactionKind.Cash, null);

        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-submit]").HasAttribute("disabled")));
        Assert.True(cut.Find("[data-testid=export-all]").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("[data-testid=export-available-range]"));
        Assert.All(cut.FindComponents<MudDatePicker>(), picker => Assert.Null(picker.Instance.MaxDate));
    }

    [Fact]
    public async Task SwitchingSelections_FitsThePageRangeAgain_InsteadOfTrimmingItStepByStep()
    {
        // The bond's entries end before the page range does; cash covers it all.
        TransactionEntryDateRangeDto bondRange = new(new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc), new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc));
        await using var context = CreateContext(CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), [Bond(5)],
            range: path => path.StartsWith("/api/transactions/bonds/", StringComparison.Ordinal) ? bondRange : _wideRange));
        var cut = Open(context, TransactionKind.Cash, null);
        cut.WaitForElement("[data-testid=export-available-range]");
        var toggle = cut.FindComponent<MudToggleGroup<TransactionKind>>();

        await cut.InvokeAsync(() => toggle.Instance.ValueChanged.InvokeAsync(TransactionKind.Bond));
        cut.WaitForAssertion(() => Assert.Equal(LocalDay(bondRange.LastPostingDate), Pickers(cut)[1].Instance.Date));
        await cut.InvokeAsync(() => toggle.Instance.ValueChanged.InvokeAsync(TransactionKind.Cash));

        cut.WaitForAssertion(() => Assert.Equal([_start.Date, _end.Date], Pickers(cut).Select(picker => picker.Instance.Date)));
    }

    [Fact]
    public async Task SwitchingSelections_KeepsTheDatesTheUserPicked()
    {
        TransactionEntryDateRangeDto bondRange = new(new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc), new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc));
        await using var context = CreateContext(CreateHandler(new HttpResponseMessage(HttpStatusCode.OK), [Bond(5)],
            range: path => path.StartsWith("/api/transactions/bonds/", StringComparison.Ordinal) ? bondRange : _wideRange));
        var cut = Open(context, TransactionKind.Cash, null);
        cut.WaitForElement("[data-testid=export-available-range]");
        var picked = new DateTime(2026, 3, 12);
        await cut.InvokeAsync(() => Pickers(cut)[1].Instance.DateChanged.InvokeAsync(picked));
        var toggle = cut.FindComponent<MudToggleGroup<TransactionKind>>();

        await cut.InvokeAsync(() => toggle.Instance.ValueChanged.InvokeAsync(TransactionKind.Bond));
        cut.WaitForAssertion(() => Assert.Equal(LocalDay(bondRange.LastPostingDate), Pickers(cut)[1].Instance.Date));
        await cut.InvokeAsync(() => toggle.Instance.ValueChanged.InvokeAsync(TransactionKind.Cash));

        cut.WaitForAssertion(() => Assert.Equal([_start.Date, picked], Pickers(cut).Select(picker => picker.Instance.Date)));
    }

    [Fact]
    public async Task ALateAnswerForAnEarlierSelection_DoesNotReplaceTheCurrentRange()
    {
        TransactionEntryDateRangeDto plnRange = new(new(2025, 1, 2, 12, 0, 0, DateTimeKind.Utc), new(2025, 2, 3, 12, 0, 0, DateTimeKind.Utc));
        var plnGate = new TaskCompletionSource();
        await using var context = CreateContext(new GatedHttpHandler(async request =>
        {
            // Answer asynchronously like a real server, so the dialog first renders before the range read starts.
            await Task.Yield();
            if (Lookup(request) is HttpResponseMessage lookup) return lookup;
            if (request.RequestUri!.Query == $"?currencyId={DefaultCurrency.PLN.Id}")
            {
                await plnGate.Task;
                return Json(plnRange);
            }

            return Json(_wideRange);
        }).CreateClient());
        var cut = Open(context, TransactionKind.Cash, "PLN");
        cut.WaitForElement("[data-testid=export-range-loading]");
        // A pending range read does not block the dated export.
        Assert.False(cut.Find("[data-testid=export-submit]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=export-all]").HasAttribute("disabled"));

        await cut.InvokeAsync(() => cut.FindComponent<MudSelect<Currency>>().Instance.ValueChanged.InvokeAsync(DefaultCurrency.USD));
        var (first, last) = (LocalDay(_wideRange.FirstPostingDate), LocalDay(_wideRange.LastPostingDate));
        cut.WaitForAssertion(() => Assert.Equal($"Available range: {DateFormatter.FormatRange(first, last)}", cut.Find("[data-testid=export-available-range]").TextContent.Trim()));
        await cut.InvokeAsync(plnGate.SetResult);
        // Let the late answer run through the dialog before checking it changed nothing.
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        cut.WaitForAssertion(() =>
        {
            Assert.Equal($"Available range: {DateFormatter.FormatRange(first, last)}", cut.Find("[data-testid=export-available-range]").TextContent.Trim());
            Assert.All(Pickers(cut), picker => Assert.Equal((first, last), (picker.Instance.MinDate, picker.Instance.MaxDate)));
            Assert.False(cut.Find("[data-testid=export-all]").HasAttribute("disabled"));
            Assert.Empty(cut.FindAll("[data-testid=export-range-loading]"));
        });
    }

    [Fact]
    public async Task ExportAll_CoversEntriesPostedNearUtcMidnight_InAnyTimeZone()
    {
        // Entries just after and just before UTC midnight fall on another local day east or west of UTC.
        TransactionEntryDateRangeDto range = new(new(2026, 2, 1, 0, 30, 0, DateTimeKind.Utc), new(2026, 2, 20, 23, 30, 0, DateTimeKind.Utc));
        var csv = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("a;b"u8.ToArray()) };
        var handler = CreateHandler(csv, range: _ => range);
        await using var context = CreateContext(handler);
        context.JSInterop.SetupVoid("financeManager.downloadFileFromBytes", _ => true);
        var cut = Open(context, TransactionKind.Cash, null);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=export-all]").HasAttribute("disabled")));

        await cut.InvokeAsync(() => cut.Find("[data-testid=export-all]").ClickAsync());

        var query = Assert.Single(handler.Requests, r => r.PathAndQuery.StartsWith("/api/transactions/cash/export?", StringComparison.Ordinal)).PathAndQuery;
        var (start, end) = (QueryDate(query, "startDate"), QueryDate(query, "endDate"));
        // The request spans whole local days: from a midnight at most a day before the first entry to the end of the last entry's day.
        Assert.InRange(range.FirstPostingDate - start, TimeSpan.Zero, TimeSpan.FromDays(1) - TimeSpan.FromTicks(1));
        Assert.InRange(end - range.LastPostingDate, TimeSpan.Zero, TimeSpan.FromDays(1) - TimeSpan.FromTicks(1));
    }

    [Fact]
    public async Task ChangingTheSelectionDuringAnExport_KeepsTheExportedSelectionsFileName()
    {
        var exportGate = new TaskCompletionSource();
        await using var context = CreateContext(new GatedHttpHandler(async request =>
        {
            if (Lookup(request) is HttpResponseMessage lookup) return lookup;
            if (request.RequestUri!.AbsolutePath.EndsWith("/export/range", StringComparison.Ordinal)) return Json(_wideRange);
            await exportGate.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("a;b"u8.ToArray()) };
        }).CreateClient());
        var download = context.JSInterop.SetupVoid("financeManager.downloadFileFromBytes", _ => true);
        var cut = Open(context, TransactionKind.Cash, "PLN");
        cut.WaitForElement("[data-testid=export-available-range]");

        // The click's task ends when the export does, which is held until the selection has changed.
        var exporting = cut.Find("[data-testid=export-submit]").ClickAsync(new());
        await cut.InvokeAsync(() => cut.FindComponent<MudSelect<Currency>>().Instance.ValueChanged.InvokeAsync(DefaultCurrency.USD));
        exportGate.SetResult();
        await exporting;

        Assert.Equal("cash-pln-20260301-20260315.csv", Assert.Single(download.Invocations).Arguments[0]);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("close")]
    [InlineData("escape")]
    public async Task ClosingDuringAnExport_AbortsIt_AndDownloadsNothing(string way)
    {
        var exportGate = new TaskCompletionSource();
        await using var context = CreateContext(new GatedHttpHandler(async request =>
        {
            if (Lookup(request) is HttpResponseMessage lookup) return lookup;
            if (request.RequestUri!.AbsolutePath.EndsWith("/export/range", StringComparison.Ordinal)) return Json(_wideRange);
            await exportGate.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("a;b"u8.ToArray()) };
        }).CreateClient());
        var download = context.JSInterop.SetupVoid("financeManager.downloadFileFromBytes", _ => true);
        var closed = 0;
        var cut = Open(context, TransactionKind.Cash, "PLN", onClose: () => closed++);
        cut.WaitForElement("[data-testid=export-available-range]");
        var exporting = cut.Find("[data-testid=export-submit]").ClickAsync(new());

        await cut.InvokeAsync(() => way switch
        {
            "cancel" => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Cancel").ClickAsync(),
            "close" => cut.Find("[aria-label='Close dialog']").ClickAsync(),
            _ => cut.Find(".fm-transaction-dialog-inner").KeyDownAsync("Escape")
        });

        // The answer is still held back, so the export can only end by being aborted.
        await exporting.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(1, closed);
        Assert.Empty(download.Invocations);
        exportGate.SetResult();
    }

    private static IReadOnlyList<IRenderedComponent<MudDatePicker>> Pickers(IRenderedComponent<TransactionsExportDialog> cut) => cut.FindComponents<MudDatePicker>();

    private static DateTime QueryDate(string pathAndQuery, string name)
    {
        var value = pathAndQuery[(pathAndQuery.IndexOf('?') + 1)..].Split('&').Single(pair => pair.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..];
        return DateTime.Parse(Uri.UnescapeDataString(value), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(value) };

    private static HttpResponseMessage? Lookup(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/api/Currency/GetAll" => Json(new List<Currency> { DefaultCurrency.PLN, DefaultCurrency.USD }),
        "/api/BondDetails" => Json(new List<BondDetails>()),
        _ => null,
    };

    private static DateTime LocalDay(DateTime utc) => utc.ToLocalTime().Date;

    /// <summary>Answers through an async callback, so a test can hold one answer back while others go through.</summary>
    private sealed class GatedHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public HttpClient CreateClient() => new(this, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request).WaitAsync(cancellationToken);
    }

    private static IRenderedComponent<TransactionsExportDialog> Open(
        BunitContext context, TransactionKind kind, string? currency, DateTime? start = null, DateTime? end = null, Action? onClose = null) =>
        context.Render<TransactionsExportDialog>(p => p
            .Add(x => x.Kind, kind)
            .Add(x => x.CurrencyCode, currency)
            .Add(x => x.RangeStart, start ?? _start)
            .Add(x => x.RangeEnd, end ?? _end)
            .Add(x => x.Close, () => onClose?.Invoke()));

    private static BondDetails Bond(int id) => new($"Bond {id}", "Issuer", new DateOnly(2023, 1, 1), new DateOnly(2030, 1, 1),
        [new BondCalculationMethod { Id = id, DateOperator = DateOperator.UntilDate, DateValue = "2030-01-01", Rate = 0.05m }])
    { Id = id };

    /// <summary>Serves the dialog's lookups, the selection's entry range (204 when <paramref name="range"/> gives none) and <paramref name="export"/> for the export itself.</summary>
    private static RecordingHttpHandler CreateHandler(
        HttpResponseMessage export, IReadOnlyList<BondDetails>? bonds = null, Func<string, TransactionEntryDateRangeDto?>? range = null, bool rangeFails = false) => new(request =>
        request.RequestUri!.AbsolutePath switch
        {
            "/api/Currency/GetAll" => new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new List<Currency> { DefaultCurrency.PLN, DefaultCurrency.USD }) },
            "/api/BondDetails" => new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(bonds ?? []) },
            var path when path.EndsWith("/export/range", StringComparison.Ordinal) && rangeFails => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            var path when path.EndsWith("/export/range", StringComparison.Ordinal) => (range ?? (_ => _wideRange))(path) is TransactionEntryDateRangeDto found
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(found) }
                : new HttpResponseMessage(HttpStatusCode.NoContent),
            _ => export
        });

    private static BunitContext CreateContext(HttpResponseMessage export) => CreateContext(CreateHandler(export));

    private static BunitContext CreateContext(RecordingHttpHandler handler) => CreateContext(handler.CreateClient());

    private static BunitContext CreateContext(HttpClient http)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new BondDetailsHttpClient(http));
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        context.Services.AddSingleton(new BondTransactionsHttpClient(http));
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        return context;
    }
}
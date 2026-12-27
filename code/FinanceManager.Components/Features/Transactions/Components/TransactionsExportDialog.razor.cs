using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Components;

/// <summary>
/// Exports one currency's cash entries or one bond's entries as CSV. Opened from the Transactions page with its current range and filters as defaults;
/// the pickers are bounded to the days of the selection's oldest and newest entry, and Export all covers exactly those days.
/// </summary>
public partial class TransactionsExportDialog : ComponentBase, IAsyncDisposable
{
    private readonly CancellationTokenSource _exportCts = new();
    private TransactionKind _kind = TransactionKind.Cash;
    private List<Currency> _currencies = [];
    private List<BondDetails> _bonds = [];
    private Currency? _currency;
    private BondDetails? _bond;
    private DateTime? _from;
    private DateTime? _to;
    // The days asked for: the page range until the user picks a date. Each range load fits these, never the previous fit,
    // so switching between selections cannot trim the dates step by step.
    private DateTime? _requestedFrom;
    private DateTime? _requestedTo;
    private bool _isDownloading;
    private string? _message;
    private Severity _messageSeverity = Severity.Error;
    private CancellationTokenSource? _rangeCts;
    private (DateTime First, DateTime Last)? _availableRange;
    private bool _isLoadingRange;
    private bool _hasNoEntries;

    /// <summary>Raised when the dialog is dismissed or its file has been downloaded; the host then removes it.</summary>
    [Parameter] public EventCallback Close { get; set; }

    /// <summary>The kind to start on. Anything but bond exports cash.</summary>
    [Parameter] public TransactionKind Kind { get; set; } = TransactionKind.Cash;

    /// <summary>The currency code to start on, e.g. the single currency filtered on the page.</summary>
    [Parameter] public string? CurrencyCode { get; set; }

    [Parameter] public DateTime RangeStart { get; set; }
    [Parameter] public DateTime RangeEnd { get; set; }

    [Inject] public required CashTransactionsHttpClient CashTransactionsHttpClient { get; set; }
    [Inject] public required BondTransactionsHttpClient BondTransactionsHttpClient { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyHttpClient { get; set; }
    [Inject] public required BondDetailsHttpClient BondDetailsHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required IJSRuntime JSRuntime { get; set; }
    [Inject] public required ILogger<TransactionsExportDialog> Logger { get; set; }

    private bool HasSelection => _kind == TransactionKind.Cash ? _currency is not null : _bond is not null;
    private bool HasValidDates => _from is DateTime from && _to is DateTime to && from <= to;
    // A dated export does not wait for the range: a slow range read must not block it.
    private bool CanExport => !_isDownloading && !_hasNoEntries && HasSelection && HasValidDates;
    private bool CanExportAll => !_isDownloading && !_isLoadingRange && HasSelection && _availableRange is not null;

    protected override async Task OnInitializedAsync()
    {
        _kind = Kind == TransactionKind.Bond ? TransactionKind.Bond : TransactionKind.Cash;
        (_requestedFrom, _requestedTo) = (RangeStart.Date, RangeEnd.Date);
        (_from, _to) = (_requestedFrom, _requestedTo);
        try
        {
            _currencies = [.. (await CurrencyHttpClient.GetAll()).OrderBy(x => x.ShortName)];
            var preferred = SettingsService.GetCurrency();
            _currency = _currencies.FirstOrDefault(x => string.Equals(x.ShortName, CurrencyCode, StringComparison.OrdinalIgnoreCase))
                ?? _currencies.FirstOrDefault(x => x.Id == preferred.Id)
                ?? _currencies.FirstOrDefault();
            _bonds = [.. (await BondDetailsHttpClient.GetAll()).OrderBy(x => x.Name)];
            _bond = _bonds.FirstOrDefault();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load the export options.");
            Show("Could not load the export options. Close the dialog and try again.", Severity.Error);
            return;
        }

        await LoadAvailableRangeAsync();
    }

    private Task OnKindChanged(TransactionKind kind)
    {
        _kind = kind;
        return OnSelectionChangedAsync();
    }

    private Task OnCurrencyChanged(Currency? currency)
    {
        _currency = currency;
        return OnSelectionChangedAsync();
    }

    private Task OnBondChanged(BondDetails? bond)
    {
        _bond = bond;
        return OnSelectionChangedAsync();
    }

    // The pickers echo a date the dialog set back through DateChanged; only a different date is the user's pick.
    private void OnFromChanged(DateTime? from)
    {
        if (from != _from) _from = _requestedFrom = from;
    }

    private void OnToChanged(DateTime? to)
    {
        if (to != _to) _to = _requestedTo = to;
    }

    private Task OnSelectionChangedAsync()
    {
        _message = null;
        return LoadAvailableRangeAsync();
    }

    // Reads the oldest and newest entry of the current selection. A newer selection cancels an older read, so a late answer never bounds the wrong pickers.
    // When the read fails the pickers stay unbounded and a dated export still works.
    private async Task LoadAvailableRangeAsync()
    {
        _rangeCts?.Cancel();
        _rangeCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_exportCts.Token);
        _rangeCts = cts;
        // Kept apart from the source, which the next read disposes.
        var token = cts.Token;
        _availableRange = null;
        _hasNoEntries = false;
        (_from, _to) = (_requestedFrom, _requestedTo);
        if (!HasSelection)
        {
            _isLoadingRange = false;
            return;
        }

        _isLoadingRange = true;
        // OnInitializedAsync renders only at its first await (the option lookups), so show the loading line now.
        StateHasChanged();
        try
        {
            var range = _kind == TransactionKind.Cash
                ? await CashTransactionsHttpClient.GetExportRangeAsync(_currency!.Id, token)
                : await BondTransactionsHttpClient.GetExportRangeAsync(_bond!.Id, token);
            token.ThrowIfCancellationRequested();
            if (range is null)
            {
                _hasNoEntries = true;
                return;
            }

            _availableRange = (LocalDay(range.FirstPostingDate), LocalDay(range.LastPostingDate));
            FitDatesToAvailableRange();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer selection or closing the dialog replaced this read.
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load the available export range.");
        }
        finally
        {
            if (ReferenceEquals(_rangeCts, cts)) _isLoadingRange = false;
        }
    }

    // Requested dates that overlap the entries are trimmed to them; dates that miss them entirely (or are missing) start on all of them.
    private void FitDatesToAvailableRange()
    {
        if (_availableRange is not (DateTime first, DateTime last)) return;
        if (_requestedFrom is not DateTime from || _requestedTo is not DateTime to || to < first || from > last)
        {
            (_from, _to) = (first, last);
            return;
        }

        _from = from < first ? first : from;
        _to = to > last ? last : to;
    }

    // The API answers in UTC; the pickers and the export work in local calendar days.
    private static DateTime LocalDay(DateTime utc) =>
        (utc.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(utc, DateTimeKind.Utc) : utc).ToLocalTime().Date;

    private Task Cancel()
    {
        // Closing the dialog also abandons a download that is still running.
        _exportCts.Cancel();
        return Close.InvokeAsync();
    }

    public ValueTask DisposeAsync()
    {
        _exportCts.Cancel();
        _rangeCts?.Dispose();
        _exportCts.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task ExportAsync() => CanExport ? ExportAsync(_from!.Value, _to!.Value) : Task.CompletedTask;

    private Task ExportAllAsync() =>
        CanExportAll && _availableRange is (DateTime first, DateTime last) ? ExportAsync(first, last) : Task.CompletedTask;

    private async Task ExportAsync(DateTime fromDay, DateTime toDay)
    {
        // The selection can change while the file downloads; the request and the file name both use the one exported.
        var (kind, currency, bond) = (_kind, _currency, _bond);
        _isDownloading = true;
        _message = null;
        try
        {
            var (start, end) = DateRangeHelper.LocalDaysToUtc(fromDay, toDay);
            var token = _exportCts.Token;
            var csv = kind == TransactionKind.Cash
                ? await CashTransactionsHttpClient.ExportCsvAsync(currency!.Id, start, end, token)
                : await BondTransactionsHttpClient.ExportCsvAsync(bond!.Id, start, end, token);
            token.ThrowIfCancellationRequested();
            if (csv.Content.Length == 0)
            {
                Show("Nothing to export in this range.", Severity.Info);
                return;
            }

            await JSRuntime.InvokeVoidAsync("financeManager.downloadFileFromBase64", FileName(kind, currency, bond, fromDay, toDay), "text/csv", Convert.ToBase64String(csv.Content));
            await Close.InvokeAsync();
        }
        catch (OperationCanceledException) when (_exportCts.IsCancellationRequested)
        {
            // The dialog was closed while the export ran.
        }
        catch (HttpRequestException ex)
        {
            Logger.LogError(ex, "Failed to export transactions.");
            Show(string.IsNullOrWhiteSpace(ex.Message) ? "Could not export the transactions." : ex.Message, Severity.Error);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to export transactions.");
            Show("Could not export the transactions.", Severity.Error);
        }
        finally
        {
            _isDownloading = false;
        }
    }

    // Named from the days the user picked: the server names the file from the UTC bounds, which can fall on the previous day.
    private static string FileName(TransactionKind kind, Currency? currency, BondDetails? bond, DateTime fromDay, DateTime toDay)
    {
        var days = $"{fromDay:yyyyMMdd}-{toDay:yyyyMMdd}";
        return kind == TransactionKind.Cash ? $"cash-{currency!.ShortName.ToLowerInvariant()}-{days}.csv" : $"bond-{bond!.Id}-{days}.csv";
    }

    private void Show(string message, Severity severity)
    {
        _message = message;
        _messageSeverity = severity;
    }
}
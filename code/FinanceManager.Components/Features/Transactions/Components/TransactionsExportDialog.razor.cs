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
    private bool _isDownloading;
    private string? _message;
    private Severity _messageSeverity = Severity.Error;
    private CancellationTokenSource? _rangeCts;
    private (DateTime First, DateTime Last)? _availableRange;
    private bool _isLoadingRange;
    private bool _hasNoEntries;

    [CascadingParameter] private IMudDialogInstance? MudDialog { get; set; }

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
    private bool CanExport => !_isDownloading && !_isLoadingRange && !_hasNoEntries && HasSelection && HasValidDates;
    private bool CanExportAll => !_isDownloading && !_isLoadingRange && HasSelection && _availableRange is not null;

    protected override async Task OnInitializedAsync()
    {
        _kind = Kind == TransactionKind.Bond ? TransactionKind.Bond : TransactionKind.Cash;
        _from = RangeStart.Date;
        _to = RangeEnd.Date;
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
        if (!HasSelection)
        {
            _isLoadingRange = false;
            return;
        }

        _isLoadingRange = true;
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

    // Dates that overlap the entries are trimmed to them; dates that miss them entirely (or are missing) start on all of them.
    private void FitDatesToAvailableRange()
    {
        if (_availableRange is not (DateTime first, DateTime last)) return;
        if (_from is not DateTime from || _to is not DateTime to || to < first || from > last)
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

    private void Cancel()
    {
        // Closing the dialog also abandons a download that is still running.
        _exportCts.Cancel();
        MudDialog?.Cancel();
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
        _isDownloading = true;
        _message = null;
        try
        {
            var (start, end) = DateRangeHelper.LocalDaysToUtc(fromDay, toDay);
            var token = _exportCts.Token;
            var csv = _kind == TransactionKind.Cash
                ? await CashTransactionsHttpClient.ExportCsvAsync(_currency!.Id, start, end, token)
                : await BondTransactionsHttpClient.ExportCsvAsync(_bond!.Id, start, end, token);
            token.ThrowIfCancellationRequested();
            if (csv.Content.Length == 0)
            {
                Show("Nothing to export in this range.", Severity.Info);
                return;
            }

            await JSRuntime.InvokeVoidAsync("financeManager.downloadFileFromBase64", FileName(fromDay, toDay), "text/csv", Convert.ToBase64String(csv.Content));
            MudDialog?.Close(DialogResult.Ok(true));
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
    private string FileName(DateTime fromDay, DateTime toDay)
    {
        var days = $"{fromDay:yyyyMMdd}-{toDay:yyyyMMdd}";
        return _kind == TransactionKind.Cash ? $"cash-{_currency!.ShortName.ToLowerInvariant()}-{days}.csv" : $"bond-{_bond!.Id}-{days}.csv";
    }

    private void Show(string message, Severity severity)
    {
        _message = message;
        _messageSeverity = severity;
    }
}
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Portfolio.Components;

/// <summary>
/// Reusable form body for recording or editing a dividend payment. Hosted inside both the Assets dividend card modal
/// and the Transactions Add dialog without a nested overlay.
/// </summary>
public partial class DividendPaymentFormBody : ComponentBase, IAsyncDisposable
{
    [Parameter] public DividendPaymentDto? Payment { get; set; }
    [Parameter] public IReadOnlyList<DividendHoldingOption>? Holdings { get; set; }
    [Parameter] public IReadOnlyList<string>? AvailableCurrencies { get; set; }
    [Parameter] public string DefaultCurrency { get; set; } = string.Empty;
    [Parameter] public bool FocusAmountOnOpen { get; set; }
    [Parameter] public EventCallback OnSaved { get; set; }
    [Parameter] public EventCallback OnCancel { get; set; }
    [Parameter] public EventCallback<bool> IsSavingChanged { get; set; }

    [Inject] public required DividendPaymentHttpClient DividendPaymentHttpClient { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyHttpClient { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required IJSRuntime JSRuntime { get; set; }

    private readonly RefreshVersionGate _lookupGate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private List<DividendHoldingOption> _holdings = [];
    private List<string> _availableCurrencies = [];
    private bool _isLoadingLookups;
    private string? _loadError;
    private string? _formError;
    private long _formHoldingId;
    private DateTime? _formPaymentDate;
    private decimal? _formAmount;
    // Once the user picks a currency themselves, changing the holding no longer overrides it.
    private bool _currencyChosen;
    private string _formCurrency = string.Empty;
    private string? _formNotes;
    private bool _saving;
    private ElementReference _form;
    private bool _focusAmountPending;

    protected override Task OnInitializedAsync()
    {
        _focusAmountPending = FocusAmountOnOpen;
        if (Holdings is not null && AvailableCurrencies is not null)
        {
            _holdings = [.. Holdings];
            _availableCurrencies = [.. AvailableCurrencies];
            InitializeFields();
            return Task.CompletedTask;
        }

        return LoadLookupsAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // The Assets dialog opens on the field the user must fill: focusing the Holding select first would scroll its long name to the end on narrow screens.
        // A touch device leaves it to the tap, so its keyboard does not cover the form on opening.
        if (_focusAmountPending && !_isLoadingLookups && _loadError is null)
        {
            _focusAmountPending = false;
            await JSRuntime.InvokeVoidAsync("financeManager.focusInitialField", _form);
        }
    }

    private async Task LoadLookupsAsync()
    {
        var version = _lookupGate.Claim();
        var ct = _lifetime.Token;
        _isLoadingLookups = true;
        _loadError = null;
        try
        {
            var holdingsTask = DividendPaymentHttpClient.GetHoldingsAsync(ct);
            var currenciesTask = LoadCurrenciesAsync(ct);

            await Task.WhenAll(holdingsTask, currenciesTask);
            if (ct.IsCancellationRequested || !_lookupGate.IsCurrent(version)) return;

            _holdings = [.. await holdingsTask];
            _availableCurrencies = [.. await currenciesTask];
            InitializeFields();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (_lookupGate.IsCurrent(version))
                _loadError = "Could not load holdings and currencies. Retry to try again.";
        }
        finally
        {
            if (_lookupGate.IsCurrent(version))
                _isLoadingLookups = false;
        }
    }

    private async Task<IReadOnlyList<string>> LoadCurrenciesAsync(CancellationToken ct)
    {
        var currencies = await CurrencyHttpClient.GetAll(ct);
        return currencies.Select(x => x.ShortName)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order()
            .ToList();
    }

    private void InitializeFields()
    {
        _formError = null;
        if (Payment is not null)
        {
            _formHoldingId = Payment.AssetListingId;
            _formPaymentDate = Payment.PaymentDate.ToDateTime(TimeOnly.MinValue);
            _formAmount = Payment.Amount;
            _formCurrency = Payment.Currency;
            _currencyChosen = true;
            _formNotes = Payment.Notes;
            return;
        }

        _formHoldingId = _holdings.FirstOrDefault()?.AssetListingId ?? 0;
        _formPaymentDate = DateTime.UtcNow.Date;
        _formAmount = null;
        _currencyChosen = false;
        _formCurrency = CurrencyFor(_formHoldingId);
        _formNotes = null;
    }

    // A payout normally arrives in the currency the holding trades in; fall back to the display currency, then the first known one.
    private string CurrencyFor(long listingId)
    {
        var tradingCurrency = _holdings.FirstOrDefault(x => x.AssetListingId == listingId)?.TradingCurrency;
        return FindCurrency(tradingCurrency) ?? FindCurrency(DefaultCurrency) ?? _availableCurrencies.FirstOrDefault() ?? string.Empty;
    }

    private string? FindCurrency(string? shortName) =>
        string.IsNullOrWhiteSpace(shortName) ? null : _availableCurrencies.FirstOrDefault(x => string.Equals(x, shortName.Trim(), StringComparison.OrdinalIgnoreCase));

    // Without this the closed select shows the raw listing id until its items have rendered.
    private string HoldingLabel(long listingId) =>
        _holdings.FirstOrDefault(x => x.AssetListingId == listingId) is DividendHoldingOption holding ? $"{holding.Name} ({holding.Ticker})" : string.Empty;

    private void OnHoldingChanged(long listingId)
    {
        _formHoldingId = listingId;
        if (!_currencyChosen) _formCurrency = CurrencyFor(listingId);
    }

    private void OnCurrencyChanged(string currency)
    {
        _formCurrency = currency;
        _currencyChosen = true;
    }

    private bool CanSave => !_isLoadingLookups && _loadError is null && !_saving
        && _formHoldingId > 0 && _formAmount is decimal amount && amount > 0
        && !string.IsNullOrWhiteSpace(_formCurrency)
        && _formPaymentDate is DateTime date && date <= DateTime.UtcNow.Date;

    private Task CancelAsync() => _saving ? Task.CompletedTask : OnCancel.InvokeAsync();

    private async Task SaveAsync()
    {
        if (!CanSave) return;
        var ct = _lifetime.Token;
        var creating = Payment is null;
        var saved = false;
        await SetSavingAsync(true);
        _formError = null;
        try
        {
            var request = new DividendPaymentRequest
            {
                AssetListingId = _formHoldingId,
                PaymentDate = DateOnly.FromDateTime(_formPaymentDate!.Value),
                Amount = _formAmount!.Value,
                Currency = _formCurrency,
                Notes = _formNotes
            };
            if (creating) await DividendPaymentHttpClient.AddAsync(request, ct);
            else await DividendPaymentHttpClient.UpdateAsync(Payment!.Id, request, ct);
            if (ct.IsCancellationRequested) return;

            Messages.Show(creating ? "Dividend recorded." : "Dividend updated.");
            saved = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (HttpRequestException ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _formError = ex.Message;
                Messages.ShowError(_formError);
            }
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested)
                _formError = "Could not confirm the save. Check the Dividend income card on Assets before retrying.";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                await SetSavingAsync(false);
        }

        if (saved && !ct.IsCancellationRequested)
            await OnSaved.InvokeAsync();
    }

    private async Task SetSavingAsync(bool saving)
    {
        if (_saving == saving) return;
        _saving = saving;
        await IsSavingChanged.InvokeAsync(saving);
    }

    public ValueTask DisposeAsync()
    {
        _lookupGate.Claim();
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
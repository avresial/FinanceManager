using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Investments.Components;

public partial class InvestmentTransactionFormBody : ComponentBase
{
    private const string _unpricedInstrumentAddedMessage =
        "Added. Automatic prices aren't available yet; an administrator has been notified.";

    [Parameter] public InvestmentTransactionDto? Transaction { get; set; }
    [Parameter] public EventCallback OnSaved { get; set; }

    /// <summary>
    /// Raised with the trade the server created, before <see cref="OnSaved"/>. Not raised for an edit or a failed save.
    /// A host that handles it also announces the creation itself (the unpriced-instrument notice stays here).
    /// </summary>
    [Parameter] public EventCallback<InvestmentTransactionDto> OnAdded { get; set; }
    [Parameter] public EventCallback OnCancel { get; set; }

    /// <summary>Raised when a save starts and ends, before <see cref="OnSaved"/>, so the host can hold its dialog open and on this form.</summary>
    [Parameter] public EventCallback<bool> IsSavingChanged { get; set; }

    /// <summary>Set by a host that keeps the form mounted while another one is shown.</summary>
    [Parameter] public bool Hidden { get; set; }

    [Inject] public required InstrumentSearchHttpClient InstrumentSearch { get; set; }
    [Inject] public required InvestmentTradesHttpClient TradesHttpClient { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILogger<InvestmentTransactionFormBody> Logger { get; set; }

    [Inject] public FinancialLabelHttpClient LabelHttpClient { get; set; } = default!;
    private List<FinancialLabel> _possibleLabels = [];
    private IReadOnlyCollection<int> _selectedLabelIds = [];

    private long? _editingId;
    private InvestmentInstrumentOptionDto? _selectedInstrument;
    private long _formListingId;
    private InvestmentTransactionType _formType = InvestmentTransactionType.Buy;
    private decimal _formQuantity = 1m;
    private decimal _formUnitPrice;
    private string _formCurrency = string.Empty;
    private DateTime? _formTradeDate = DateTime.Today;
    private decimal? _formFee;
    private string? _formNotes;
    private bool _saving;
    private MudAutocomplete<InvestmentInstrumentOptionDto>? _instrumentField;
    private bool _instrumentListOpen;
    private bool _wasHidden;
    private bool _initializing;
    private int _priceRequestVersion;
    private bool _isPriceLoading;
    private bool _noPriceAvailable;
    private string? _error;
    private string _lastSearchQuery = string.Empty;
    private bool _lastSearchReturnedEmpty;
    private List<string> _availableCurrencies = BuildDefaultCurrencyCodes();

    protected override async Task OnInitializedAsync()
    {
        // Save stays off until the form holds the trade being edited; saving earlier would add a new trade.
        _initializing = true;
        try
        {
            await LoadLabelsAsync();
            _selectedLabelIds = Transaction?.Labels?.Select(x => x.Id).ToArray() ?? [];
            await EnsureCurrenciesLoadedAsync();
            await ResetFormAsync();
        }
        finally
        {
            _initializing = false;
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        var justHidden = Hidden && !_wasHidden;
        _wasHidden = Hidden;
        // Cancels a search that is still pending: its result list renders outside the form and would open over the form shown instead.
        if (justHidden && _instrumentField is not null) await _instrumentField.CloseMenuAsync();
    }

    private async Task LoadLabelsAsync()
    {
        try
        {
            _possibleLabels = await LabelHttpClient.Get(0, int.MaxValue);
        }
        catch (Exception ex)
        {
            // Labels are optional, so a failed load must not stop the form from opening or saving.
            Logger.LogWarning(ex, "Could not load labels for InvestmentTransactionForm");
            _possibleLabels = [];
        }
    }

    // A transaction painted from a snapshot may have no label data. Sending null then leaves its stored labels unchanged.
    private int[]? GetLabelIdsForUpdate() =>
        Transaction?.Labels is null && _selectedLabelIds.Count == 0 ? null : [.. _selectedLabelIds];

    private async Task EnsureCurrenciesLoadedAsync()
    {
        try
        {
            var fetched = await CurrencyHttpClient.GetAll();
            if (fetched.Count > 0)
            {
                _availableCurrencies = fetched
                    .Select(c => c.ShortName)
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Falling back to default currency list for InvestmentTransactionForm");
        }
    }

    private async Task ResetFormAsync()
    {
        _priceRequestVersion++;
        _isPriceLoading = false;
        _editingId = Transaction?.Id;
        _lastSearchQuery = string.Empty;
        _lastSearchReturnedEmpty = false;
        InstrumentSearchResultDto? listing = null;
        if (Transaction is not null)
        {
            try
            {
                listing = await InstrumentSearch.GetListingAsync(Transaction.AssetListingId);
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Could not load listing {ListingId} while initializing edit form", Transaction.AssetListingId);
            }
        }

        _selectedInstrument = Transaction is null ? null : new InvestmentInstrumentOptionDto
        {
            ResultId = $"listing:{Transaction.AssetListingId}",
            Source = InstrumentOptionSource.Existing,
            AssetListingId = Transaction.AssetListingId,
            Ticker = listing?.Ticker ?? Transaction.Ticker,
            DisplayName = listing?.DisplayName ?? string.Empty,
            ExchangeName = listing?.ExchangeName ?? Transaction.ExchangeName,
            TradingCurrency = listing?.Currency ?? Transaction.Currency
        };
        _formListingId = Transaction?.AssetListingId ?? 0;
        _formType = (InvestmentTransactionType?)Transaction?.Type ?? InvestmentTransactionType.Buy;
        _formQuantity = Transaction?.Quantity ?? 1m;
        _formUnitPrice = Transaction?.UnitPrice ?? 0m;
        _formCurrency = Transaction?.Currency ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(_formCurrency)
            && !_availableCurrencies.Contains(_formCurrency, StringComparer.OrdinalIgnoreCase))
        {
            _availableCurrencies = [.. _availableCurrencies, _formCurrency];
        }

        _formTradeDate = Transaction?.TradeDate.ToDateTime(TimeOnly.MinValue) ?? DateTime.Today;
        _formFee = Transaction?.Fee;
        _formNotes = Transaction?.Notes;
        _noPriceAvailable = false;
        _error = null;
    }

    private bool HasInstrument => _selectedInstrument is { Source: InstrumentOptionSource.Existing, AssetListingId: > 0 }
        || _selectedInstrument is { Source: InstrumentOptionSource.External, ResultId: not null and not "" };

    private bool IsUnsupportedExternalEdit => _editingId is not null
        && _selectedInstrument?.Source == InstrumentOptionSource.External;

    private bool RequiresManualCurrencySelection => _selectedInstrument is not null
        && string.IsNullOrWhiteSpace(_selectedInstrument.TradingCurrency);

    private bool ShowUnrecognizedInputWarning => _selectedInstrument is null
        && _lastSearchReturnedEmpty
        && !string.IsNullOrWhiteSpace(_lastSearchQuery);

    private bool CanSave => !_initializing && !_isPriceLoading && !IsUnsupportedExternalEdit && HasInstrument && _formQuantity > 0 && _formUnitPrice >= 0
        && _formTradeDate is not null && !string.IsNullOrWhiteSpace(_formCurrency);

    private void OnInstrumentTextChanged(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            _lastSearchQuery = string.Empty;
            _lastSearchReturnedEmpty = false;
        }
    }

    private async Task OnInstrumentSelectedAsync(InvestmentInstrumentOptionDto? dto)
    {
        _priceRequestVersion++;
        _isPriceLoading = false;
        _selectedInstrument = dto;
        _noPriceAvailable = false;
        _error = null;
        if (dto is null)
        {
            _formListingId = 0;
            _formCurrency = string.Empty;
            _formUnitPrice = 0m;
            return;
        }

        _lastSearchReturnedEmpty = false;
        // A price loaded for the previous instrument must not carry over to one without a quote.
        _formUnitPrice = 0m;
        _formCurrency = !string.IsNullOrWhiteSpace(dto.TradingCurrency)
            ? dto.TradingCurrency
            : GetDefaultCurrencyCode();

        if (!string.IsNullOrWhiteSpace(_formCurrency)
            && !_availableCurrencies.Contains(_formCurrency, StringComparer.OrdinalIgnoreCase))
        {
            _availableCurrencies = [.. _availableCurrencies, _formCurrency];
        }

        if (dto.AssetListingId is long listingId)
        {
            _formListingId = listingId;
            await RefreshFormPriceAsync();
        }
        else
        {
            _formListingId = 0;
            _noPriceAvailable = true;
        }
    }

    private async Task OnTradeDateChangedAsync(DateTime? value)
    {
        _formTradeDate = value;
        if (_selectedInstrument?.AssetListingId is > 0)
            await RefreshFormPriceAsync();
    }

    private async Task RefreshFormPriceAsync()
    {
        var version = ++_priceRequestVersion;
        _isPriceLoading = false;
        _noPriceAvailable = false;
        if (_selectedInstrument?.AssetListingId is not long listingId || _formTradeDate is not DateTime tradeDate)
        {
            _formUnitPrice = 0m;
            return;
        }

        if (string.IsNullOrWhiteSpace(_selectedInstrument.TradingCurrency))
        {
            _noPriceAvailable = true;
            return;
        }

        _isPriceLoading = true;
        try
        {
            var priceInfo = await InstrumentSearch.GetListingPriceAsync(listingId, DateOnly.FromDateTime(tradeDate));
            if (version != _priceRequestVersion) return;

            if (priceInfo?.LatestPrice is decimal price)
                _formUnitPrice = price;
            else
            {
                _formUnitPrice = 0m;
                _noPriceAvailable = true;
            }
        }
        catch (Exception ex)
        {
            if (version != _priceRequestVersion) return;

            Logger.LogError(ex, "Failed to fetch price for listing {ListingId}", listingId);
            _formUnitPrice = 0m;
            _noPriceAvailable = true;
        }
        finally
        {
            if (version == _priceRequestVersion)
                _isPriceLoading = false;
        }
    }

    private async Task<IEnumerable<InvestmentInstrumentOptionDto>> SearchInstrumentsAsync(string value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            _lastSearchQuery = string.Empty;
            _lastSearchReturnedEmpty = false;
            return [];
        }

        var trimmed = value.Trim();
        try
        {
            var results = await InstrumentSearch.SearchInstrumentsAsync(trimmed, cancellationToken: cancellationToken);
            var filtered = (_editingId is null
                ? results
                : results.Where(x => x.Source == InstrumentOptionSource.Existing)).ToList();
            _lastSearchQuery = trimmed;
            _lastSearchReturnedEmpty = filtered.Count == 0;
            return filtered;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to search instrument listings for '{Query}'", trimmed);
            _lastSearchQuery = trimmed;
            _lastSearchReturnedEmpty = true;
            return [];
        }
    }

    private async Task SaveAsync()
    {
        if (IsUnsupportedExternalEdit)
        {
            _error = "External instruments cannot replace an existing instrument while editing.";
            Messages.ShowError(_error);
            return;
        }

        if (_saving || !CanSave) return;
        await SetSavingAsync(true);
        _error = null;
        try
        {
            var tradeDate = DateOnly.FromDateTime(_formTradeDate!.Value);
            if (_editingId is long id)
            {
                await TradesHttpClient.UpdateAsync(id, new UpdateInvestmentTradeRequest(
                    _formListingId, (InvestmentTransactionTypeDto)_formType, _formQuantity, _formUnitPrice, _formCurrency, tradeDate, _formFee, _formNotes, GetLabelIdsForUpdate()));

                Messages.Show("Transaction updated.");
            }
            else
            {
                var listingId = _selectedInstrument?.Source == InstrumentOptionSource.Existing ? _formListingId : (long?)null;
                var externalResultId = _selectedInstrument?.Source == InstrumentOptionSource.External ? _selectedInstrument.ResultId : null;
                var added = await TradesHttpClient.CreateAsync(new CreateInvestmentTradeRequest(
                    listingId, (InvestmentTransactionTypeDto)_formType, _formQuantity, _formUnitPrice, _formCurrency, tradeDate, _formFee, _formNotes, externalResultId, _selectedLabelIds.ToArray()));
                if (added is null)
                {
                    _error = "Could not save the transaction.";
                    Messages.ShowError(_error);
                    return;
                }

                if (!added.AutomaticPricesAvailable)
                    Messages.Show(_unpricedInstrumentAddedMessage);
                else if (!OnAdded.HasDelegate)
                    Messages.Show("Transaction added.");

                await OnAdded.InvokeAsync(added);
            }

            await SetSavingAsync(false);
            await OnSaved.InvokeAsync();
        }
        catch (HttpRequestException ex) when (!string.IsNullOrWhiteSpace(ex.Message))
        {
            Logger.LogWarning(ex, "Rejected investment transaction save");
            _error = ex.Message;
            Messages.ShowError(_error);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to save investment transaction");
            _error = "Could not save the transaction. Please try again.";
            Messages.ShowError(_error);
        }
        finally
        {
            await SetSavingAsync(false);
        }
    }

    private async Task SetSavingAsync(bool saving)
    {
        if (_saving == saving) return;
        _saving = saving;
        await IsSavingChanged.InvokeAsync(saving);
    }

    private string GetDefaultCurrencyCode()
    {
        var preferred = SettingsService.GetCurrency()?.ShortName;
        if (!string.IsNullOrWhiteSpace(preferred))
            return preferred;

        return _availableCurrencies.FirstOrDefault() ?? DefaultCurrency.USD.ShortName;
    }

    private static List<string> BuildDefaultCurrencyCodes() =>
        new[] { DefaultCurrency.PLN.ShortName, DefaultCurrency.USD.ShortName }
            .Concat(DefaultCurrency.CommonCurrencies.Select(c => c.ShortName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string FormatInstrumentLabel(InvestmentInstrumentOptionDto? option)
    {
        if (option is null) return string.Empty;
        if (string.IsNullOrWhiteSpace(option.DisplayName) || option.DisplayName == option.Ticker) return option.Ticker;
        return $"{option.Ticker} — {option.DisplayName}";
    }

    internal static string FormatInstrumentSubtitle(InvestmentInstrumentOptionDto option)
    {
        var hasName = !string.IsNullOrWhiteSpace(option.ExchangeName);
        var hasMic = !string.IsNullOrWhiteSpace(option.ExchangeMic);
        var venue = (hasName, hasMic) switch
        {
            (true, true) when !string.Equals(option.ExchangeName, option.ExchangeMic, StringComparison.OrdinalIgnoreCase) =>
                $"{option.ExchangeName} ({option.ExchangeMic})",
            (true, _) => option.ExchangeName,
            (false, true) => option.ExchangeMic!,
            _ => "Unknown venue"
        };

        var currency = !string.IsNullOrWhiteSpace(option.TradingCurrency)
            ? option.TradingCurrency
            : "Unknown currency";

        return $"{venue} · {currency} · {GetSourceLabel(option.Source)}";
    }

    private static string GetSourceLabel(InstrumentOptionSource source) =>
        source == InstrumentOptionSource.Existing ? "Existing" : "External";
}
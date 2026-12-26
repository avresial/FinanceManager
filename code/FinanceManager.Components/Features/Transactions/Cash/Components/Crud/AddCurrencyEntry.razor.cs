using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Models;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Contracts.Transactions.Cash;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Cash.Components.Crud;

public partial class AddCurrencyEntry : ComponentBase
{
    private Currency _currency = DefaultCurrency.PLN;
    private List<Currency> _currencies = [];
    private bool _isAdding;
    private string[] _errors = [];
    private MudForm? _form;

    private DateTime? _postingDate;
    private TimeSpan? _time;

    public string Description { get; set; } = string.Empty;
    public string? ContractorDetails { get; set; }
    private readonly SignedEntryAmount _amount = new() { Outgoing = true };
    public decimal? BalanceChange
    {
        get => _amount.Value;
        set => _amount.Value = value;
    }

    private IReadOnlyCollection<string> _selectedLabels = [];
    private List<FinancialLabel> _possibleLabels = [];
    [Parameter] public RenderFragment? CustomButton { get; set; }
    [Parameter] public EventCallback ActionCompleted { get; set; }

    /// <summary>Raised when a save starts and ends, before <see cref="ActionCompleted"/>, so the host can hold its dialog open and on this form.</summary>
    [Parameter] public EventCallback<bool> IsSavingChanged { get; set; }

    /// <summary>Opens the form filled in, e.g. with the proceeds of a sale. Read once, when the form loads; the user can still change every field.</summary>
    [Parameter] public CashEntryPrefill? Prefill { get; set; }

    [Inject] public required CashTransactionsHttpClient CashTransactionsHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }
    [Inject] public required ILogger<AddCurrencyEntry> Logger { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required FinancialLabelHttpClient FinancialLabelHttpClient { get; set; }
    [Inject] public required FinanceManager.Components.Features.Currencies.HttpClients.CurrencyHttpClient CurrencyHttpClient { get; set; }


    protected override async Task OnInitializedAsync()
    {
        (_postingDate, _time) = PostingTimestamp.LocalNow(DateTimeProvider.UtcNow);
        var allLabelsCount = await FinancialLabelHttpClient.GetCount();

        _possibleLabels = (await FinancialLabelHttpClient.Get(0, allLabelsCount)).ToList();
    }
    protected override async Task OnParametersSetAsync()
    {
        if (_currencies.Count > 0) return;
        _currencies = [.. (await CurrencyHttpClient.GetAll()).OrderBy(x => x.ShortName)];
        var preferred = SettingsService.GetCurrency();
        _currency = _currencies.FirstOrDefault(x => x.Id == preferred.Id) ?? _currencies.FirstOrDefault() ?? preferred;
        ApplyPrefill();
    }

    private void ApplyPrefill()
    {
        if (Prefill is null) return;

        _postingDate = Prefill.Date.ToDateTime(TimeOnly.MinValue);
        Description = Prefill.Description;
        _amount.Outgoing = Prefill.Amount < 0;
        // An amount in a currency the user cannot pick would be booked in the wrong one, so it is left for them to fill in.
        if (_currencies.FirstOrDefault(x => string.Equals(x.ShortName, Prefill.CurrencyCode, StringComparison.OrdinalIgnoreCase)) is not Currency currency) return;

        _currency = currency;
        BalanceChange = Prefill.Amount;
    }

    public async Task Add()
    {
        if (_isAdding) return;
        await SetSavingAsync(true);
        _errors = [];
        try
        {
            if (_form is null)
            {
                _errors = ["Form initialization error. Please try again."];
                return;
            }

            await _form.Validate();

            if (!_form.IsValid)
            {
                _errors = ["Check the highlighted fields before saving."];
                return;
            }
            if (!BalanceChange.HasValue)
            {
                _errors = ["Balance change is required."];
                return;
            }
            if (!_postingDate.HasValue || !_time.HasValue)
            {
                _errors = ["Date and time are required."];
                return;
            }

            DateTime date = PostingTimestamp.FromLocal(_postingDate.Value, _time.Value);

            try
            {
                await CashTransactionsHttpClient.CreateAsync(new CreateCashEntryRequest(
                    _currency.Id, date, BalanceChange.Value, Description, ContractorDetails, [.. GetLabels().Select(x => x.Id)]));
            }
            // The owner routes explain a rejection (plan quota, validation); show their message.
            catch (HttpRequestException ex) when (!string.IsNullOrWhiteSpace(ex.Message))
            {
                Logger.LogWarning(ex, "Rejected entry add");
                _errors = [ex.Message];
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Error adding entry");
                _errors = ["Could not add the entry. Please try again."];
            }
            if (_errors.Length == 0)
            {
                _ = TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
                await SetSavingAsync(false);
                await ActionCompleted.InvokeAsync();
            }
        }
        finally
        {
            await SetSavingAsync(false);
        }
    }

    private async Task SetSavingAsync(bool saving)
    {
        if (_isAdding == saving) return;
        _isAdding = saving;
        await IsSavingChanged.InvokeAsync(saving);
    }

    public IEnumerable<FinancialLabel> GetLabels()
    {
        if (_selectedLabels is null || _selectedLabels.Count() == 0) yield break;

        foreach (var selectedLabel in _selectedLabels)
        {
            var existingLabel = _possibleLabels.FirstOrDefault(x => x.Name == selectedLabel);
            if (existingLabel is null) continue;
            yield return existingLabel;
        }
    }
    public async Task Cancel()
    {
        await ActionCompleted.InvokeAsync();
    }
}
using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Bonds.Components.Crud;

public partial class AddBondEntry : ComponentBase
{

    private Currency _currency = DefaultCurrency.PLN;
    private bool _isAdding;
    private string[] _errors = [];
    private MudForm? _form;

    private DateTime? _postingDate;
    private TimeSpan? _time;

    private readonly SignedEntryAmount _amount = new() { Outgoing = false };
    public decimal? ValueChange
    {
        get => _amount.Value;
        set => _amount.Value = value;
    }

    private BondDetails? _selectedBond;
    private List<BondDetails> _possibleBonds = [];

    private string _description = string.Empty;

    private IReadOnlyCollection<string> _selectedLabels = [];
    private List<FinancialLabel> _possibleLabels = [];
    [Parameter] public RenderFragment? CustomButton { get; set; }
    [Parameter] public EventCallback ActionCompleted { get; set; }

    /// <summary>Raised when a save starts and ends, before <see cref="ActionCompleted"/>, so the host can hold its dialog open and on this form.</summary>
    [Parameter] public EventCallback<bool> IsSavingChanged { get; set; }

    [Parameter] public MaturedBondHoldingDto? Redemption { get; set; }

    [Inject] public required BondTransactionsHttpClient BondTransactionsHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }
    [Inject] public required ILogger<AddBondEntry> Logger { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required FinancialLabelHttpClient FinancialLabelHttpClient { get; set; }
    [Inject] public required BondDetailsHttpClient BondDetailsHttpClient { get; set; }


    protected override async Task OnInitializedAsync()
    {
        (_postingDate, _time) = PostingTimestamp.LocalNow(DateTimeProvider.UtcNow);
        // Apply the suggestion once, so a parent render cannot overwrite the user's edits.
        if (Redemption is MaturedBondHoldingDto holding)
        {
            _postingDate = holding.MaturityDate.ToDateTime(TimeOnly.MinValue);
            ValueChange = -holding.Units;
        }
        var allLabelsCount = await FinancialLabelHttpClient.GetCount();
        _possibleLabels = (await FinancialLabelHttpClient.Get(0, allLabelsCount)).ToList();

        _possibleBonds = await BondDetailsHttpClient.GetAll();
        if (Redemption is not null)
            _selectedBond = _possibleBonds.FirstOrDefault(bond => bond.Id == Redemption.BondDetailsId);
    }
    protected override void OnParametersSet()
    {
        _currency = SettingsService.GetCurrency();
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
            if (!ValueChange.HasValue)
            {
                _errors = ["Value change is required."];
                return;
            }
            if (!_postingDate.HasValue || !_time.HasValue)
            {
                _errors = ["Date and time are required."];
                return;
            }
            if (_selectedBond is null)
            {
                _errors = ["Bond selection is required."];
                return;
            }

            DateTime date = PostingTimestamp.FromLocal(_postingDate.Value, _time.Value);

            var description = _description?.Trim() ?? string.Empty;
            try
            {
                await BondTransactionsHttpClient.CreateAsync(new SaveBondEntryRequest(
                    _selectedBond.Id, date, ValueChange.Value, description, [.. GetLabels().Select(x => x.Id)]));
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
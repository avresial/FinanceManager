using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Labels.Entities;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class EditLabelPage : ComponentBase
{
    private bool _isUpdatingName;
    private bool _hasLoadError;

    private MudForm? _nameForm;
    private FinancialLabel? _labelData;

    private bool _isLoadingPage;
    private bool _success;
    public string? NameField { get; set; }
    private string _selectedClassification = string.Empty;

    [Inject] public required FinancialLabelHttpClient FinancialLabelHttpClient { get; set; }

    [Inject] public required StatusMessages Messages { get; set; }

    [Parameter] public required int LabelId { get; set; }

    protected override async Task OnParametersSetAsync()
    {
        _isLoadingPage = true;
        _labelData = null;
        _hasLoadError = false;

        try
        {
            _labelData = await FinancialLabelHttpClient.Get(LabelId);
            if (_labelData is null)
            {
                _isLoadingPage = false;
                return;
            }
            NameField = _labelData.Name;
            _selectedClassification = _labelData.Classifications
                .FirstOrDefault(c => c.Kind == FinancialLabelClassificationCatalog.SpendingNecessityKind)?.Value
                ?? string.Empty;
        }
        catch (Exception)
        {
            _hasLoadError = true;
        }

        _isLoadingPage = false;
    }

    private async Task SetClassificationAsync()
    {
        if (_labelData is null || string.IsNullOrEmpty(_selectedClassification)) return;

        var result = await FinancialLabelHttpClient.AddClassification(
            new(_labelData.Id, FinancialLabelClassificationCatalog.SpendingNecessityKind, _selectedClassification));

        if (!result)
        {
            Messages.ShowError("Failed to set classification.");
            return;
        }

        Messages.Show($"Classification set to '{_selectedClassification}'.");

        _labelData = await FinancialLabelHttpClient.Get(_labelData.Id);
        if (_labelData is not null)
            _selectedClassification = _labelData.Classifications
                .FirstOrDefault(c => c.Kind == FinancialLabelClassificationCatalog.SpendingNecessityKind)?.Value
                ?? string.Empty;
    }
    private async Task UpdateNameAsync()
    {
        if (_isUpdatingName) return;
        _isUpdatingName = true;
        try
        {
            if (_labelData is null) return;
            if (NameField is null) return;
            if (_nameForm is null) return;

            await _nameForm.Validate();
            if (_nameForm.IsValid)
            {
                var submittedName = NameField.Trim();
                var submittedLabelId = _labelData.Id;
                // A label deleted a moment ago still has its name until that is sent.
                if (!await Messages.SendDeletesAsync()) return;
                var failure = "Failed to change name.";
                var result = false;
                try
                {
                    result = await FinancialLabelHttpClient.UpdateName(submittedLabelId, submittedName);
                }
                catch (InvalidOperationException ex)
                {
                    failure = ex.Message;
                }

                // The page may have navigated to another label while the request ran.
                if (_labelData is null || _labelData.Id != submittedLabelId) return;
                if (!result)
                {
                    Messages.ShowError(failure);
                    return;
                }
                else
                {
                    _labelData.Name = submittedName;
                    Messages.Show("Name changed successfully.");
                }
            }
        }
        finally
        {
            _isUpdatingName = false;
        }
    }

    private static IEnumerable<string> ValidateName(string pw)
    {
        if (!string.IsNullOrWhiteSpace(pw))
            yield break;

        yield return "Name is required!";
        yield break;
    }
}
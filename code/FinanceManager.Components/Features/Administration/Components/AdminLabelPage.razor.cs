using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminLabelPage : ComponentBase, IDisposable
{
    private const int _suggestionSampleSize = 100;
    private const int _maxSuggestions = 5;

    private bool _isLoading = true;
    private int _labelsCount;
    private int _elementsPerPage = 20;
    private int _pagesCount;
    private string _searchText = string.Empty;

    private bool _hasLoadError;
    private bool _isDisposed;
    private IReadOnlyList<FinancialLabel> _allElements = [];
    private IReadOnlyList<FinancialLabel> _filteredElements = [];
    private IEnumerable<FinancialLabel> _elements = [];

    private bool _showSuggestions;
    private bool _isLoadingSuggestions;
    private bool _suggestionsRan;
    private List<LabelSuggestion> _suggestions = [];
    private List<LabelSuggestion> _visibleSuggestions = [];
    private readonly HashSet<string> _processing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _removing = [];
    private readonly HashSet<string> _dismissed = new(StringComparer.OrdinalIgnoreCase);

    public MudTable<FinancialLabel>? Table { get; set; }
    public int SelectedPage { get; set; } = 1;

    [Inject] public required FinancialLabelHttpClient FinancialLabelHttpClient { get; set; }
    [Inject] public required NavigationManager NavigationManager { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required IDialogService Dialogs { get; set; }

    protected override Task OnInitializedAsync() => LoadAsync();

    public void Dispose() => _isDisposed = true;

    private void ReportLoadFailure()
    {
        if (_isDisposed) return;
        _isLoading = false;
        _hasLoadError = true;
        Messages.ShowError("Unable to load the labels.", async () =>
        {
            await LoadAsync();
            StateHasChanged();
        });
    }

    private async Task LoadAsync()
    {
        _isLoading = true;
        _hasLoadError = false;
        try
        {
            _labelsCount = await FinancialLabelHttpClient.GetCount();
            if (_labelsCount == 0)
            {
                NavigationManager.NavigateTo("Admin/AddLabel");
                return;
            }
        }
        catch (Exception)
        {
            ReportLoadFailure();
            return;
        }

        try
        {
            _allElements = (await FinancialLabelHttpClient.Get(0, _labelsCount)).ToList();
            ApplyFilter();
        }
        catch (Exception)
        {
            ReportLoadFailure();
            return;
        }

        _isLoading = false;
    }

    private void PageChanged(int page)
    {
        SelectedPage = page;
        _elements = PageItems(page);
    }

    // Asks first, unlike other deletes: it changes the transactions of every user.
    private async Task AskToRemoveLabel(FinancialLabel label)
    {
        if (await Dialogs.ShowMessageBoxAsync("Remove label?",
            $"\"{label.Name}\" is removed from all users' transactions. The transactions themselves stay. This cannot be undone.",
            yesText: "Remove", cancelText: "Cancel", options: new DialogOptions { CloseOnEscapeKey = true }) == true)
            await RemoveLabel(label);
    }

    private async Task RemoveLabel(FinancialLabel label)
    {
        if (!_removing.Add(label.Id)) return;

        string? problem;
        try
        {
            problem = await FinancialLabelHttpClient.Delete(label.Id) ? null : "The server could not do it.";
        }
        catch (InvalidOperationException ex)
        {
            problem = ex.Message;
        }
        finally
        {
            _removing.Remove(label.Id);
        }

        if (problem is not null)
        {
            // Try again works on this page, so it is not offered once the user has left.
            Messages.ShowError($"{label.Name} was not removed. {problem}", _isDisposed ? null : () => RemoveLabel(label));
            return;
        }

        _allElements = [.. _allElements.Where(item => item.Id != label.Id)];
        ApplyFilter();
        Messages.Show($"{label.Name} removed.");
        StateHasChanged();
    }

    private void OnSearchChanged(string value)
    {
        _searchText = value ?? string.Empty;
        SelectedPage = 1;
        ApplyFilter();
    }

    private IEnumerable<FinancialLabel> PageItems(int page) =>
        _filteredElements.Skip((page - 1) * _elementsPerPage).Take(_elementsPerPage).ToList();

    private void ApplyFilter()
    {
        _filteredElements = [.. _allElements.Where(item =>
            string.IsNullOrWhiteSpace(_searchText) || item.Name.Contains(_searchText, StringComparison.OrdinalIgnoreCase))];

        _pagesCount = _filteredElements.Count == 0 ? 0 : (int)Math.Ceiling((double)_filteredElements.Count / _elementsPerPage);

        if (_pagesCount == 0)
        {
            SelectedPage = 1;
            _elements = [];
            return;
        }

        if (SelectedPage > _pagesCount)
            SelectedPage = _pagesCount;

        _elements = PageItems(SelectedPage);
    }

    private async Task LoadSuggestions()
    {
        _showSuggestions = true;
        _isLoadingSuggestions = true;
        _suggestionsRan = false;

        try
        {
            _suggestions = await FinancialLabelHttpClient.GetSuggestions(_suggestionSampleSize, _maxSuggestions);
            _dismissed.Clear();
            RefreshVisibleSuggestions();
            _suggestionsRan = true;
        }
        catch (Exception ex)
        {
            Messages.ShowError($"Failed to load suggestions: {ex.Message}");
        }
        finally
        {
            _isLoadingSuggestions = false;
        }
    }

    private async Task AddSuggestion(LabelSuggestion suggestion)
    {
        if (!_processing.Add(suggestion.Name)) return;

        try
        {
            var ok = await FinancialLabelHttpClient.Add(new AddFinancialLabel(suggestion.Name));
            if (ok)
            {
                Messages.Show($"Label '{suggestion.Name}' added.");
                _dismissed.Add(suggestion.Name);
                RefreshVisibleSuggestions();
                await ReloadLabels();
            }
            else
            {
                Messages.ShowError($"Failed to add label '{suggestion.Name}'.");
            }
        }
        catch (InvalidOperationException ex)
        {
            Messages.ShowError(ex.Message);
        }
        finally
        {
            _processing.Remove(suggestion.Name);
        }
    }

    private void DismissSuggestion(LabelSuggestion suggestion)
    {
        _dismissed.Add(suggestion.Name);
        RefreshVisibleSuggestions();
    }

    private void CloseSuggestions()
    {
        _showSuggestions = false;
        _suggestionsRan = false;
        _suggestions = [];
        _visibleSuggestions = [];
        _dismissed.Clear();
    }

    private void RefreshVisibleSuggestions() =>
        _visibleSuggestions = _suggestions.Where(s => !_dismissed.Contains(s.Name)).ToList();

    private async Task ReloadLabels()
    {
        try
        {
            _labelsCount = await FinancialLabelHttpClient.GetCount();
            _allElements = (await FinancialLabelHttpClient.Get(0, _labelsCount)).ToList();
            ApplyFilter();
        }
        catch
        {
            Messages.ShowError("Failed to refresh labels after adding a new one.");
        }
    }
}
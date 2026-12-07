using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Import;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Transactions.Cash.Components.Import;

public partial class CurrencyEntryConflictResolver
{
    [Inject] public required CashTransactionsHttpClient CashTransactions { get; set; }
    [Inject] public required ILogger<CurrencyEntryConflictResolver> Logger { get; set; }

    [Parameter, EditorRequired] public IReadOnlyCollection<ImportJobConflict> JobConflicts { get; set; } = [];
    [Parameter, EditorRequired] public Guid JobId { get; set; }
    [Parameter, EditorRequired] public string CurrencyCode { get; set; } = string.Empty;
    [Parameter] public bool SkipExactMatches { get; set; } = true;
    [Parameter] public EventCallback<IReadOnlyCollection<string>> OnConflictsResolved { get; set; }
    [Parameter] public EventCallback OnResolutionChanged { get; set; }
    [Parameter] public EventCallback OnResolveFailed { get; set; }

    private bool _isLoading = false;
    private string? _errorMessage;
    private List<DayGroup> _dayGroups = [];
    private readonly Dictionary<DateTime, ResolveChoice> _dayChoices = new();

    public int ResolvedCount => _dayChoices.Count;
    public int UnresolvedCount => Math.Max(0, _dayGroups.Count - _dayChoices.Count);
    public int ImportedCount => _dayChoices.Values.Count(c => c == ResolveChoice.Imported);
    public int ExistingCount => _dayChoices.Values.Count(c => c == ResolveChoice.Existing);
    public bool AllResolved => _dayGroups.Count > 0 && _dayChoices.Count == _dayGroups.Count;

    protected override void OnParametersSet()
    {
        _isLoading = true;
        try
        {
            var source = JobConflicts
                .Where(jc => !string.IsNullOrWhiteSpace(jc.ConflictId))
                .Select(jc => new ResolverConflict(jc.Conflict, jc.ConflictId));

            _dayGroups = source
                .Where(c => c.Conflict.ImportEntry is not null || c.Conflict.ExistingEntry is not null)
                .Where(c => !SkipExactMatches || !c.Conflict.IsExactMatch)
                .GroupBy(c => (c.Conflict.ImportEntry?.PostingDate ?? c.Conflict.ExistingEntry!.PostingDate).Date)
                .OrderBy(g => g.Key)
                .Select(g => new DayGroup(g.Key, g.ToList()))
                .ToList();

            // Prune day choices for days that disappeared between renders.
            var presentDays = new HashSet<DateTime>(_dayGroups.Select(g => g.Date));
            foreach (var key in _dayChoices.Keys.Where(k => !presentDays.Contains(k)).ToList())
                _dayChoices.Remove(key);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error initializing {Component}", nameof(CurrencyEntryConflictResolver));
        }
        _isLoading = false;
    }

    public ResolveChoice? GetDayChoice(DateTime date) =>
        _dayChoices.TryGetValue(date, out var c) ? c : null;

    public async Task PickDay(DateTime date, ResolveChoice choice)
    {
        _dayChoices[date] = choice;
        await OnResolutionChanged.InvokeAsync();
        StateHasChanged();
    }

    public async Task PickAll(ResolveChoice choice)
    {
        foreach (var g in _dayGroups)
            _dayChoices[g.Date] = choice;
        await OnResolutionChanged.InvokeAsync();
        StateHasChanged();
    }

    public async Task SubmitAsync()
    {
        if (_dayChoices.Count == 0)
            return;

        _isLoading = true;
        _errorMessage = null;
        var resolvedConflictIds = new List<string>();
        try
        {
            var decisions = new List<CurrencyImportConflictResolutionDecisionDto>();
            foreach (var g in _dayGroups)
            {
                if (!_dayChoices.TryGetValue(g.Date, out var choice)) continue;
                foreach (var c in g.Conflicts)
                {
                    decisions.Add(new CurrencyImportConflictResolutionDecisionDto(
                        c.ConflictId,
                        choice == ResolveChoice.Imported,
                        choice == ResolveChoice.Existing));
                    resolvedConflictIds.Add(c.ConflictId);
                }
            }

            if (decisions.Count == 0)
            {
                _isLoading = false;
                return;
            }

            var request = new CurrencyImportResolveConflictsRequestDto
            {
                JobId = JobId,
                Decisions = decisions
            };
            await CashTransactions.ResolveAsyncCurrencyImportConflictsAsync(request);
            await OnConflictsResolved.InvokeAsync(resolvedConflictIds);
            _dayChoices.Clear();
        }
        catch (Exception ex)
        {
            _errorMessage = "Could not submit conflict decisions. Please try again.";
            Logger.LogError(ex, "Error submitting conflict resolutions");
            await OnResolveFailed.InvokeAsync();
        }
        _isLoading = false;
        StateHasChanged();
    }

    private static (List<ExistingDisplayRow> Rows, (int TotalCount, string Label)? SurplusSummary) GetExistingDisplay(DayGroup day)
    {
        List<ExistingDisplayRow> rows =
        [
            .. day.Conflicts
                .Where(c => c.Conflict.ExistingEntry is not null)
                .Select(c => new ExistingDisplayRow(c.Conflict.ExistingEntry!.PostingDate, c.Conflict.ExistingEntry.ValueChange, MatchCount: null,
                    NotInFile: c.Conflict.ImportEntry is null))
        ];

        var surplusMatches = ImportConflictExistingDisplay.GroupSurplusMatches(
            day.Conflicts,
            c => c.Conflict.ImportEntry,
            c => c.Conflict.ExistingMatchCount,
            e => (ImportConflictExistingDisplay.TruncateToSecond(e.PostingDate), e.ValueChange));

        rows.AddRange(surplusMatches.Select(m => new ExistingDisplayRow(m.Entry.PostingDate, m.Entry.ValueChange, m.Count, NotInFile: false)));

        var summary = ImportConflictExistingDisplay.DescribeSurplusSummary(surplusMatches.Count, surplusMatches.Sum(m => m.Count));
        return (rows, summary);
    }

    public enum ResolveChoice { Imported, Existing }

    private sealed record ResolverConflict(ImportConflict Conflict, string ConflictId);
    private sealed record DayGroup(DateTime Date, List<ResolverConflict> Conflicts);
    private sealed record ExistingDisplayRow(DateTime PostingDate, decimal ValueChange, int? MatchCount, bool NotInFile);
}
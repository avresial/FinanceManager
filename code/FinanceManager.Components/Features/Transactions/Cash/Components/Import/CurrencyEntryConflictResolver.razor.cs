using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Shared.Helpers;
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
    [Parameter] public string? FileName { get; set; }
    [Parameter] public int AlreadySaved { get; set; }
    [Parameter] public EventCallback<IReadOnlyCollection<string>> OnConflictsResolved { get; set; }
    [Parameter] public EventCallback OnResolutionChanged { get; set; }
    [Parameter] public bool ShowSubmitError { get; set; }
    [Parameter] public EventCallback OnResolveFailed { get; set; }

    private bool _isSubmitting;
    private readonly Dictionary<(DateOnly Date, int Partition), bool> _choices = [];
    private IReadOnlyList<ImportConflictReview.Day> _days = [];

    protected override void OnParametersSet() => _days = BuildReview();

    private async Task Pick(((DateOnly Date, int Partition) Key, bool UseFile) choice)
    {
        if (_isSubmitting) return;
        _choices[choice.Key] = choice.UseFile;
        await OnResolutionChanged.InvokeAsync();
    }
    public string? Outcome { get; private set; }
    public bool AllResolved => !_isSubmitting && _days.Count > 0 && _days.All(day => _choices.ContainsKey(day.Key));

    public async Task PickAll(ResolveChoice choice)
    {
        if (_isSubmitting)
            return;

        foreach (var day in _days) _choices[day.Key] = choice == ResolveChoice.Imported;
        await OnResolutionChanged.InvokeAsync();
    }

    public async Task SubmitAsync()
    {
        if (!AllResolved)
            return;

        _isSubmitting = true;
        var resolvedConflictIds = new List<string>();
        try
        {
            await OnResolutionChanged.InvokeAsync();
            var decisions = JobConflicts
                .Where(conflict => !conflict.IsResolved && !conflict.Conflict.IsExactMatch)
                .Select(conflict =>
                {
                    var useFile = _choices[(DateOnly.FromDateTime(conflict.Conflict.DateTime), 0)];
                    return new CurrencyImportConflictResolutionDecisionDto(conflict.ConflictId, useFile, !useFile);
                })
                .ToList();
            if (decisions.Count == 0)
                return;

            resolvedConflictIds.AddRange(decisions.Select(decision => decision.ConflictId));
            var request = new CurrencyImportResolveConflictsRequestDto
            {
                JobId = JobId,
                Decisions = decisions
            };
            await CashTransactions.ResolveAsyncCurrencyImportConflictsAsync(request);
            Outcome = "Import review saved.";
            await OnConflictsResolved.InvokeAsync(resolvedConflictIds);
            _choices.Clear();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error submitting conflict resolutions");
            await OnResolveFailed.InvokeAsync();
        }
        finally
        {
            _isSubmitting = false;
            await OnResolutionChanged.InvokeAsync();
            StateHasChanged();
        }
    }

    private IReadOnlyList<ImportConflictReview.Day> BuildReview() =>
        JobConflicts.Where(conflict => !conflict.IsResolved && !conflict.Conflict.IsExactMatch)
            .Select(conflict => conflict.Conflict)
            .GroupBy(conflict => conflict.DateTime.Date)
            .OrderBy(day => day.Key)
            .Select(day =>
            {
                var matches = ImportConflictExistingDisplay.GroupSurplusMatches(day,
                    conflict => conflict.ImportEntry, conflict => conflict.ExistingMatchCount,
                    row => (ImportConflictExistingDisplay.TruncateToSecond(row.PostingDate), row.ValueChange));
                return new ImportConflictReview.Day(DateOnly.FromDateTime(day.Key),
                    day.Where(conflict => conflict.ImportEntry is not null).Select(conflict =>
                    {
                        var row = conflict.ImportEntry!;
                        return FormatRow(row.PostingDate, row.ContractorDetails, row.Description, row.ValueChange);
                    }).ToArray(),
                    day.Where(conflict => conflict.ExistingEntry is not null).Select(conflict =>
                    {
                        var row = conflict.ExistingEntry!;
                        return FormatRow(row.PostingDate, row.ContractorDetails, row.Description, row.ValueChange, canRemove: conflict.ImportEntry is null);
                    }).ToArray(),
                    matches.Sum(match => match.Count));
            })
            .ToArray();

    private ImportConflictReview.Row FormatRow(DateTime time, string? contractor, string? description, decimal amount, bool canRemove = false)
    {
        var timeLabel = time.ToString("HH:mm", DateFormatter.Culture);
        var title = string.IsNullOrWhiteSpace(contractor) ? timeLabel : contractor;
        var detail = string.IsNullOrWhiteSpace(contractor) ? description : $"{timeLabel} · {description}";
        return new(title, detail, MoneyFormatter.FormatSigned(amount, CurrencyCode), amount > 0, canRemove);
    }

    public enum ResolveChoice { Imported, Existing }
}
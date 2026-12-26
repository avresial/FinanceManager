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

    /// <summary>How many rows the file has on each day. The server does not report the rows that are in both.</summary>
    [Parameter] public IReadOnlyDictionary<DateOnly, int> FileRowsByDay { get; set; } = new Dictionary<DateOnly, int>();

    [Parameter] public int AlreadySaved { get; set; }
    [Parameter] public EventCallback<IReadOnlyCollection<string>> OnConflictsResolved { get; set; }
    [Parameter] public EventCallback OnResolutionChanged { get; set; }
    [Parameter] public bool ShowSubmitError { get; set; }
    [Parameter] public EventCallback OnResolveFailed { get; set; }

    private bool _isSubmitting;
    private readonly Dictionary<(DateOnly Date, int Partition), bool> _choices = [];
    private IReadOnlyList<ImportConflictReview.Day> _days = [];

    private (IReadOnlyCollection<ImportJobConflict> Conflicts, string CurrencyCode)? _reviewed;

    protected override void OnParametersSet()
    {
        // The wizard passes the conflicts on every render; the same ones must keep the same days, so only a changed day renders.
        if (_reviewed is var (conflicts, currencyCode) && currencyCode == CurrencyCode && conflicts.SequenceEqual(JobConflicts))
            return;

        _reviewed = (JobConflicts, CurrencyCode);
        _days = BuildReview();
    }

    // The wizard shows the summary in its footer and can read it only once this component exists.
    protected override Task OnAfterRenderAsync(bool firstRender) => firstRender ? OnResolutionChanged.InvokeAsync() : Task.CompletedTask;

    private async Task Pick(((DateOnly Date, int Partition) Key, bool UseFile) choice)
    {
        if (_isSubmitting) return;
        _choices[choice.Key] = choice.UseFile;
        await OnResolutionChanged.InvokeAsync();
    }

    public string? Outcome { get; private set; }
    public string Summary => ImportConflictReview.Summarize(_days, _choices);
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
            Outcome = ImportConflictReview.DescribeOutcome(_days, _choices);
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
                var date = DateOnly.FromDateTime(day.Key);
                var file = day.Where(conflict => conflict.ImportEntry is not null).Select(conflict =>
                {
                    var row = conflict.ImportEntry!;
                    return FormatRow(row.PostingDate, row.ContractorDetails, row.Description, row.ValueChange) with { SameSaved = conflict.ExistingMatchCount };
                }).ToArray();
                return new ImportConflictReview.Day(date,
                    file,
                    day.Where(conflict => conflict.ExistingEntry is not null).Select(conflict =>
                    {
                        var row = conflict.ExistingEntry!;
                        return FormatRow(row.PostingDate, row.ContractorDetails, row.Description, row.ValueChange, canRemove: conflict.ImportEntry is null);
                    }).ToArray(),
                    // Every file row of a reviewed day is either listed as a difference or paired with a saved entry.
                    Math.Max(0, FileRowsByDay.GetValueOrDefault(date) - file.Length));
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
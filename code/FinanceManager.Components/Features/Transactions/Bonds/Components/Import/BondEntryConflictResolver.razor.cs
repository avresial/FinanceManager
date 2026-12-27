using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using System.Net;

namespace FinanceManager.Components.Features.Transactions.Bonds.Components.Import;

public partial class BondEntryConflictResolver
{
    [Inject] public required BondTransactionsHttpClient BondTransactionsHttpClient { get; set; }
    [Inject] public required BondDetailsHttpClient BondDetailsHttpClient { get; set; }
    [Inject] public required ILogger<BondEntryConflictResolver> Logger { get; set; }

    [Parameter] public required IReadOnlyCollection<BondImportConflict> Conflicts { get; set; }
    [Parameter] public string? FileName { get; set; }
    [Parameter] public int AlreadySaved { get; set; }

    /// <summary>
    /// Every row of the import. Accepting a bond's day submits all of its rows for that bond and day, and the server
    /// makes the owner's entries there match them.
    /// </summary>
    [Parameter, EditorRequired] public required IReadOnlyList<BondEntryImportRecordDto> ImportRows { get; set; }

    /// <summary>The saved entries the conflicts were made from, sent back with the accepted days.</summary>
    [Parameter] public IReadOnlyCollection<BondImportReviewedDay> ReviewedDays { get; set; } = [];

    /// <summary>Saved entries changed since the review, so nothing was saved; the result holds the fresh comparison of those days.</summary>
    [Parameter] public EventCallback<BondImportResult> OnOutdated { get; set; }
    [Parameter] public EventCallback OnResolutionChanged { get; set; }
    [Parameter] public EventCallback OnSubmitted { get; set; }

    private bool _isSubmitting;
    private readonly Dictionary<(DateOnly Date, int Partition), bool> _choices = [];
    private IReadOnlyList<ImportConflictReview.Day> _days = [];

    private IReadOnlyCollection<BondImportConflict>? _reviewed;

    protected override void OnParametersSet()
    {
        // The same conflicts must keep the same days, so a choice renders only its own day.
        if (ReferenceEquals(_reviewed, Conflicts))
            return;

        _reviewed = Conflicts;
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
    private string? _errorMessage;
    private IReadOnlyList<ImportConflictReview.Day>? _outdated;
    public bool HasSubmitError => _errorMessage is not null;
    private Dictionary<int, string> _bondNamesById = [];

    protected override async Task OnInitializedAsync()
    {
        // The first render comes before the names arrive and must show the days already.
        OnParametersSet();
        try
        {
            var bonds = await BondDetailsHttpClient.GetAll();
            _bondNamesById = bonds.ToDictionary(x => x.Id, x => x.Name);
            _days = BuildReview();
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Failed to load bond details for name resolution");
        }
    }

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
        _errorMessage = null;
        _outdated = null;
        try
        {
            await OnResolutionChanged.InvokeAsync();
            var acceptedRows = ImportRows.Where(row => IsAccepted((DateOnly.FromDateTime(row.PostingDate), row.BondDetailsId))).ToList();
            if (acceptedRows.Count > 0)
            {
                var result = await BondTransactionsHttpClient.ResolveImportAsync(
                    new(acceptedRows, [.. ReviewedDays.Where(day => IsAccepted((day.Date, day.BondDetailsId)))]));
                if (result.Conflicts.Count > 0)
                {
                    await OnOutdated.InvokeAsync(result);
                    var changed = result.ReviewedDays.Select(day => (day.Date, day.BondDetailsId)).ToHashSet();
                    foreach (var key in changed) _choices.Remove(key);
                    _outdated = [.. _days.Where(day => changed.Contains(day.Key))];
                    return;
                }

                if (result.Failed > 0 || result.Errors.Count > 0)
                {
                    // A change that only removes rows can fail without any entry to count.
                    _errorMessage = (result.Failed, result.Errors.Count) switch
                    {
                        (0, _) => $"The changes could not be saved: {result.Errors[0]}",
                        (_, > 0) => $"{result.Failed} entries could not be imported: {result.Errors[0]}",
                        _ => $"{result.Failed} entries could not be imported.",
                    };
                    return;
                }
            }

            Outcome = ImportConflictReview.DescribeOutcome(_days, _choices);
            _choices.Clear();
            await OnSubmitted.InvokeAsync();
        }
        // The server explains a rejected request (such as units with too many decimals); show that, as the import step does.
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            _errorMessage = ex.Message;
            Logger.LogWarning(ex, "Conflict resolutions rejected");
        }
        catch (Exception ex)
        {
            _errorMessage = "Could not submit conflict decisions. Please try again.";
            Logger.LogError(ex, "Error submitting conflict resolutions");
        }
        finally
        {
            _isSubmitting = false;
            await OnResolutionChanged.InvokeAsync();
            StateHasChanged();
        }
    }

    private bool IsAccepted((DateOnly Date, int Partition) key) => _choices.TryGetValue(key, out var useFile) && useFile;

    public string GetBondName(int bondDetailsId) =>
        _bondNamesById.TryGetValue(bondDetailsId, out var name) ? name : $"Bond #{bondDetailsId}";

    private IReadOnlyList<ImportConflictReview.Day> BuildReview() =>
        Conflicts.GroupBy(conflict => (Date: conflict.DateTime.Date, Bond: conflict.ImportEntry?.BondDetailsId ?? conflict.ExistingEntry!.BondDetailsId))
            .Where(day => day.Any(conflict => !conflict.IsExactMatch))
            .OrderBy(day => day.Key.Date)
            .ThenBy(day => day.Key.Bond)
            .Select(day => new ImportConflictReview.Day(DateOnly.FromDateTime(day.Key.Date),
                day.Where(conflict => !conflict.IsExactMatch && conflict.ImportEntry is not null).Select(conflict =>
                {
                    var row = conflict.ImportEntry!;
                    return FormatRow(row.PostingDate, row.Description, row.ValueChange) with { SameSaved = conflict.ExistingMatchCount };
                }).ToArray(),
                day.Where(conflict => !conflict.IsExactMatch && conflict.ExistingEntry is not null).Select(conflict =>
                {
                    var row = conflict.ExistingEntry!;
                    return FormatRow(row.PostingDate, row.Description, row.ValueChange, canRemove: conflict.ImportEntry is null);
                }).ToArray(),
                day.Count(conflict => conflict.IsExactMatch), day.Key.Bond, GetBondName(day.Key.Bond)))
            .ToArray();

    // The day heading names the bond already.
    private static ImportConflictReview.Row FormatRow(DateTime time, string? description, decimal units, bool canRemove = false)
    {
        var timeLabel = time.ToString("HH:mm", DateFormatter.Culture);
        var hasDescription = !string.IsNullOrWhiteSpace(description);
        return new(hasDescription ? description! : timeLabel, hasDescription ? timeLabel : null, $"{MoneyFormatter.FormatSigned(units)} units", units > 0, canRemove);
    }

    public enum ResolveChoice { Imported, Existing }
}
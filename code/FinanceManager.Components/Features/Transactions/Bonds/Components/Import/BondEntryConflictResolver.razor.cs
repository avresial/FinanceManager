using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Import.Components;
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
    [Parameter] public bool SkipExactMatches { get; set; } = true;

    /// <summary>
    /// Every row of the import. Accepting a day submits all rows of each of its bonds on that day, and the server
    /// replaces the owner's entries there with them.
    /// </summary>
    [Parameter, EditorRequired] public required IReadOnlyList<BondEntryImportRecordDto> ImportRows { get; set; }

    [Parameter] public EventCallback OnResolutionChanged { get; set; }
    [Parameter] public EventCallback OnSubmitted { get; set; }

    private bool _isLoading;
    private string? _errorMessage;
    private List<DayGroup> _dayGroups = [];
    private readonly Dictionary<DateTime, ResolveChoice> _dayChoices = new();
    private Dictionary<int, string> _bondNamesById = [];

    public int ResolvedCount => _dayChoices.Count;
    public int UnresolvedCount => Math.Max(0, _dayGroups.Count - _dayChoices.Count);
    public int ImportedCount => _dayChoices.Values.Count(c => c == ResolveChoice.Imported);
    public int ExistingCount => _dayChoices.Values.Count(c => c == ResolveChoice.Existing);
    public bool AllResolved => _dayGroups.Count > 0 && _dayChoices.Count == _dayGroups.Count;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            var bonds = await BondDetailsHttpClient.GetAll();
            _bondNamesById = bonds.ToDictionary(x => x.Id, x => x.Name);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Failed to load bond details for name resolution");
        }
    }

    protected override void OnParametersSet()
    {
        _isLoading = true;
        try
        {
            _dayGroups = Conflicts
                .Where(c => c.ImportEntry is not null || c.ExistingEntry is not null)
                .Where(c => !SkipExactMatches || !c.IsExactMatch)
                .GroupBy(c => (c.ImportEntry?.PostingDate ?? c.ExistingEntry!.PostingDate).Date)
                .OrderBy(g => g.Key)
                .Select(g => new DayGroup(g.Key, g.ToList()))
                .ToList();


            var presentDays = new HashSet<DateTime>(_dayGroups.Select(g => g.Date));
            foreach (var key in _dayChoices.Keys.Where(k => !presentDays.Contains(k)).ToList())
                _dayChoices.Remove(key);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error initializing {Component}", nameof(BondEntryConflictResolver));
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
        try
        {
            // "Imported" replaces each accepted (day, bond) with the file's rows; "Existing" sends nothing for its day.
            var acceptedPartitions = _dayGroups
                .Where(g => _dayChoices.TryGetValue(g.Date, out var choice) && choice == ResolveChoice.Imported)
                .SelectMany(g => g.Conflicts.Select(c => (g.Date, BondDetailsId: c.ImportEntry?.BondDetailsId ?? c.ExistingEntry!.BondDetailsId)))
                .ToHashSet();
            var acceptedRows = ImportRows.Where(r => acceptedPartitions.Contains((r.PostingDate.Date, r.BondDetailsId))).ToList();
            if (acceptedRows.Count > 0)
            {
                var result = await BondTransactionsHttpClient.ResolveImportAsync(acceptedRows);
                if (result.Failed > 0 || result.Errors.Count > 0)
                {
                    _errorMessage = result.Errors.Count > 0
                        ? $"{result.Failed} entries could not be imported: {result.Errors[0]}"
                        : $"{result.Failed} entries could not be imported.";
                    _isLoading = false;
                    StateHasChanged();
                    return;
                }
            }

            _dayChoices.Clear();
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
        _isLoading = false;
        StateHasChanged();
    }

    public string GetBondName(int bondDetailsId) =>
        _bondNamesById.TryGetValue(bondDetailsId, out var name) ? name : $"Bond #{bondDetailsId}";

    private static (List<ExistingDisplayRow> Rows, (int TotalCount, string Label)? SurplusSummary) GetExistingDisplay(DayGroup day)
    {
        List<ExistingDisplayRow> rows =
        [
            .. day.Conflicts
                .Where(c => c.ExistingEntry is not null)
                .Select(c => new ExistingDisplayRow(c.ExistingEntry!.PostingDate, c.ExistingEntry.ValueChange, c.ExistingEntry.BondDetailsId, MatchCount: null,
                    NotInFile: c.ImportEntry is null))
        ];

        var surplusMatches = ImportConflictExistingDisplay.GroupSurplusMatches(
            day.Conflicts,
            c => c.ImportEntry,
            c => c.ExistingMatchCount,
            e => (ImportConflictExistingDisplay.TruncateToSecond(e.PostingDate), e.ValueChange, e.BondDetailsId));

        rows.AddRange(surplusMatches.Select(m => new ExistingDisplayRow(m.Entry.PostingDate, m.Entry.ValueChange, m.Entry.BondDetailsId, m.Count, NotInFile: false)));

        var summary = ImportConflictExistingDisplay.DescribeSurplusSummary(surplusMatches.Count, surplusMatches.Sum(m => m.Count));
        return (rows, summary);
    }

    public enum ResolveChoice { Imported, Existing }

    private sealed record DayGroup(DateTime Date, List<BondImportConflict> Conflicts);
    private sealed record ExistingDisplayRow(DateTime PostingDate, decimal ValueChange, int BondDetailsId, int? MatchCount, bool NotInFile);
}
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
    /// Every row of the import. Accepting a bond's day submits all of its rows for that bond and day, and the server
    /// makes the owner's entries there match them.
    /// </summary>
    [Parameter, EditorRequired] public required IReadOnlyList<BondEntryImportRecordDto> ImportRows { get; set; }

    [Parameter] public EventCallback OnResolutionChanged { get; set; }
    [Parameter] public EventCallback OnSubmitted { get; set; }

    private bool _isLoading;
    private string? _errorMessage;
    private List<DayGroup> _dayGroups = [];
    private readonly Dictionary<(DateTime Date, int BondDetailsId), ResolveChoice> _dayChoices = new();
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
                // One review group per (day, bond), so each bond's day can be kept or replaced on its own.
                .GroupBy(c => (Date: (c.ImportEntry?.PostingDate ?? c.ExistingEntry!.PostingDate).Date, BondDetailsId: c.ImportEntry?.BondDetailsId ?? c.ExistingEntry!.BondDetailsId))
                .OrderBy(g => g.Key.Date)
                .ThenBy(g => g.Key.BondDetailsId)
                .Select(g => new DayGroup(g.Key.Date, g.Key.BondDetailsId, g.ToList()))
                .ToList();


            var presentDays = new HashSet<(DateTime, int)>(_dayGroups.Select(g => g.Key));
            foreach (var key in _dayChoices.Keys.Where(k => !presentDays.Contains(k)).ToList())
                _dayChoices.Remove(key);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error initializing {Component}", nameof(BondEntryConflictResolver));
        }
        _isLoading = false;
    }

    public ResolveChoice? GetChoice(DateTime date, int bondDetailsId) =>
        _dayChoices.TryGetValue((date, bondDetailsId), out var c) ? c : null;

    public async Task Pick(DateTime date, int bondDetailsId, ResolveChoice choice)
    {
        _dayChoices[(date, bondDetailsId)] = choice;
        await OnResolutionChanged.InvokeAsync();
        StateHasChanged();
    }

    public async Task PickAll(ResolveChoice choice)
    {
        foreach (var g in _dayGroups)
            _dayChoices[g.Key] = choice;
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
                .Where(g => _dayChoices.TryGetValue(g.Key, out var choice) && choice == ResolveChoice.Imported)
                .Select(g => g.Key)
                .ToHashSet();
            var acceptedRows = ImportRows.Where(r => acceptedPartitions.Contains((r.PostingDate.Date, r.BondDetailsId))).ToList();
            if (acceptedRows.Count > 0)
            {
                var result = await BondTransactionsHttpClient.ResolveImportAsync(acceptedRows);
                if (result.Failed > 0 || result.Errors.Count > 0)
                {
                    // A change that only removes rows can fail without any entry to count.
                    _errorMessage = (result.Failed, result.Errors.Count) switch
                    {
                        (0, _) => $"The changes could not be saved: {result.Errors[0]}",
                        (_, > 0) => $"{result.Failed} entries could not be imported: {result.Errors[0]}",
                        _ => $"{result.Failed} entries could not be imported.",
                    };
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

    private sealed record DayGroup(DateTime Date, int BondDetailsId, List<BondImportConflict> Conflicts)
    {
        public (DateTime Date, int BondDetailsId) Key => (Date, BondDetailsId);
    }
    private sealed record ExistingDisplayRow(DateTime PostingDate, decimal ValueChange, int BondDetailsId, int? MatchCount, bool NotInFile);
}
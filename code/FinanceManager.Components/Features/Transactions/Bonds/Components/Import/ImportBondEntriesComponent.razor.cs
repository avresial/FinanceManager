using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Features.Transactions.Import.Readers;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Domain.Transactions.Import.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Transactions.Bonds.Components.Import;

public partial class ImportBondEntriesComponent : ImportEntriesComponentBase<ImportBondEntriesComponent>
{
    private string? _selectedPostingDateHeader;
    private string? _selectedValueChangeHeader;
    private string? _selectedBondHeader;
    private string? _selectedDescriptionHeader;
    private List<(DateTime PostingDate, decimal ValueChange, int BondDetailsId, string BondName, string Description)> _mappedPreview = [];
    private BondImportResult? _importResult;
    private bool _conflictsResolved;
    private List<BondDetails> _possibleBonds = [];
    private IReadOnlyList<BondEntryImportRecordDto>? _importRows;

    [Inject] public required BondDetailsHttpClient BondDetailsHttpClient { get; set; }
    [Inject] public required BondTransactionsHttpClient BondTransactionsHttpClient { get; set; }

    private BondEntryConflictResolver? _resolverRef;

    protected override int MinimumHeaderCount => 3;
    protected override bool HasMappedPreview => _mappedPreview.Any();
    protected override bool CanSubmitConflicts => !_isImportingData && _resolverRef?.AllResolved == true;
    protected override string ConflictActionLabel => _resolverRef?.HasSubmitError == true ? "Try again" : "Finish";
    private string? _reviewOutcome;
    private string CompletionMessage => _reviewOutcome ?? $"{_importResult?.Imported ?? 0} rows saved. No differences to review.";
    private int ExactMatches => _importResult?.Conflicts.Count(conflict => conflict.IsExactMatch) ?? 0;
    protected override bool HasUnresolvedConflicts =>
        !_conflictsResolved &&
        _importResult is not null &&
        _importResult.Conflicts.Any(c => !c.IsExactMatch);

    protected override async Task OnInitializedAsync()
    {
        if (ReviewSession.Bond is var (result, rows, fileName))
        {
            _importResult = result;
            _importRows = rows;
            _fileName = fileName;
            _step1Complete = _step2Complete = true;
            _stepIndex = 2;
            _step3Complete = result.Failed == 0;
            AddImportMessages(result);
        }

        try
        {
            _possibleBonds = await BondDetailsHttpClient.GetAll();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load bond details for import.");
        }
    }

    protected override Task<(List<string> Headers, List<List<string>> Data)?> ReadCsvAsync(
        string content,
        string delimiter,
        CancellationToken cancellationToken)
    {
        return ImportStockModelReader.Read(content, delimiter, cancellationToken);
    }

    protected override Task ApplySuggestedMappings()
    {
        return ApplySuggestedMappings(suggestion =>
        {
            switch (suggestion.MappedFieldName)
            {
                case "PostingDate":
                    _selectedPostingDateHeader = suggestion.OriginalHeaderName;
                    break;
                case "ValueChange":
                    _selectedValueChangeHeader = suggestion.OriginalHeaderName;
                    break;
                case "Bond":
                    _selectedBondHeader = suggestion.OriginalHeaderName;
                    break;
                case "Description":
                    _selectedDescriptionHeader = suggestion.OriginalHeaderName;
                    break;
            }
        });
    }

    protected override void OnMappingChanged()
    {
        _erorrs.Clear();
        _mappedPreview.Clear();

        if (string.IsNullOrWhiteSpace(_selectedPostingDateHeader) ||
            string.IsNullOrWhiteSpace(_selectedValueChangeHeader) ||
            string.IsNullOrWhiteSpace(_selectedBondHeader))
        {
            _step2Complete = false;
            return;
        }

        try
        {
            _mappedPreview = BondImportMapper
                .MapEntries(_selectedPostingDateHeader, _selectedValueChangeHeader, _selectedBondHeader, _headers, _rawPreview, _possibleBonds, _selectedDescriptionHeader)
                .ToList();
        }
        catch (Exception ex)
        {
            _erorrs.Add(ex.Message);
        }

        _step2Complete = _erorrs.Count == 0 && _mappedPreview.Count != 0;
    }

    protected override async Task BeginImport()
    {
        if (_isImportingData)
            return;

        _isImportingData = true;
        ReviewSession.Bond = null;
        _resolverRef = null;
        _importResult = null;
        _importRows = null;
        _reviewOutcome = null;
        _warnings.Clear();
        _conflictsResolved = false;

        if (string.IsNullOrEmpty(_uploadedContent))
        {
            _erorrs.Add("No data to import.");
            _step3Complete = false;
            _isImportingData = false;
            return;
        }

        try
        {
            EnsureRequiredMapping();

            var (headers, data) = await ReadCsvAsync(_uploadedContent, Delimiter, CancellationToken.None)
                ?? throw new Exception("Failed to read data for import.");

            var entries = BondImportMapper
                .MapEntries(_selectedPostingDateHeader!, _selectedValueChangeHeader!, _selectedBondHeader!, headers, data, _possibleBonds, _selectedDescriptionHeader)
                .Select(x => new BondEntryImportRecordDto(x.PostingDate, x.ValueChange, x.BondDetailsId, x.Description))
                .ToList();

            // Keep the mapped rows: resolving conflicts re-submits the rows of every accepted key.
            var session = ImportStatusMessages.Session;
            var result = await BondTransactionsHttpClient.ImportAsync(entries);
            if (session != ImportStatusMessages.Session)
            {
                _isImportingData = false;
                return;
            }
            _importRows = entries;
            _importResult = result;
            if (HasUnresolvedConflicts)
                ReviewSession.Bond = (_importResult, entries, _fileName);
            AddImportMessages(_importResult);
            if (_importResult.Imported > 0)
                await PublishCommittedImportAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Import failed");
            _erorrs.Add($"Import failed - {ex.Message}");
            _step3Complete = false;
            _isImportingData = false;
            return;
        }

        await SaveMappingChoices();

        // The completion panel says that all entries were added, so a refused row must not lead to it.
        _step3Complete = _importResult is not { Failed: > 0 };
        _isImportingData = false;
    }

    public override async Task Clear()
    {
        await base.Clear();

        _conflictsResolved = false;
        ReviewSession.Bond = null;
        _importResult = null;
        _reviewOutcome = null;
        _importRows = null;
    }

    protected override void ResetMappingState()
    {
        _selectedPostingDateHeader = null;
        _selectedValueChangeHeader = null;
        _selectedBondHeader = null;
        _selectedDescriptionHeader = null;
        _mappedPreview.Clear();
    }

    protected override async Task SubmitConflictsAsync()
    {
        if (_resolverRef is not null)
            await _resolverRef.SubmitAsync();
    }

    // The other days keep their conflicts, and with them the choices already made.
    private void OnReviewOutdated(BondImportResult fresh)
    {
        if (_importResult is not BondImportResult reviewed) return;

        var changed = fresh.ReviewedDays.Select(day => (day.Date, day.BondDetailsId)).ToHashSet();
        _importResult = reviewed with
        {
            Conflicts = [.. reviewed.Conflicts.Where(conflict => !changed.Contains((DateOnly.FromDateTime(conflict.DateTime),
                conflict.ImportEntry?.BondDetailsId ?? conflict.ExistingEntry!.BondDetailsId))), .. fresh.Conflicts],
            ReviewedDays = [.. reviewed.ReviewedDays.Where(day => !changed.Contains((day.Date, day.BondDetailsId))), .. fresh.ReviewedDays],
        };
        if (ReviewSession.Bond is var (_, rows, fileName))
            ReviewSession.Bond = (_importResult, rows, fileName);
    }

    // Accepted conflicts were just written, so the menu may now have something to show even when nothing was imported before.
    private async Task OnConflictsSubmitted()
    {
        _conflictsResolved = true;
        ReviewSession.Bond = null;
        _reviewOutcome = _resolverRef?.Outcome;
        if (_reviewOutcome is string outcome) ImportStatusMessages.Show(outcome);
        await PublishCommittedImportAsync();
    }

    private void EnsureRequiredMapping()
    {
        if (string.IsNullOrEmpty(_selectedPostingDateHeader))
            throw new Exception("Posting date header is not selected.");

        if (string.IsNullOrEmpty(_selectedValueChangeHeader))
            throw new Exception("Value change header is not selected.");

        if (string.IsNullOrEmpty(_selectedBondHeader))
            throw new Exception("Bond column is not selected.");
    }

    private async Task SaveMappingChoices()
    {
        if (string.IsNullOrEmpty(_selectedPostingDateHeader) ||
            string.IsNullOrEmpty(_selectedValueChangeHeader) ||
            string.IsNullOrEmpty(_selectedBondHeader))
            return;

        List<HeaderMappingRequestItemDto> mappingItems =
        [
            new(_selectedPostingDateHeader, "PostingDate"),
            new(_selectedValueChangeHeader, "ValueChange"),
            new(_selectedBondHeader, "Bond")
        ];
        if (!string.IsNullOrEmpty(_selectedDescriptionHeader))
            mappingItems.Add(new(_selectedDescriptionHeader, "Description"));

        await SaveMappingChoices(
            mappingItems,
            "Bond mapping choices saved successfully",
            "Failed to save bond mapping choices");
    }

    private void AddImportMessages(BondImportResult? importResult)
    {
        if (importResult is null)
            return;

        if (importResult.Failed > 0)
        {
            var reason = importResult.Errors.Count > 0 ? $": {importResult.Errors[0]}" : ".";
            _warnings.Add($"{importResult.Imported} imported, {importResult.Failed} not imported{reason}");
        }
    }
}
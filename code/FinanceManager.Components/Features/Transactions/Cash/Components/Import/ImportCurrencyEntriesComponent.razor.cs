using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Services;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Features.Transactions.Import.Readers;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Import;
using FinanceManager.Domain.Transactions.Import.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Transactions.Cash.Components.Import;

public partial class ImportCurrencyEntriesComponent :
    ImportEntriesComponentBase<ImportCurrencyEntriesComponent>,
    IAsyncDisposable
{
    private string? _selectedPostingDateHeader;
    private string? _selectedValueChangeHeader;
    private string? _selectedContractorDetailsHeader;
    private string? _selectedDescriptionHeader;
    private List<(DateTime PostingDate, decimal ValueChange, string? ContractorDetails, string? Description)> _mappedPreview = [];
    private List<Currency> _currencies = [];
    private Currency? _currency;
    private (Guid JobId, string CurrencyCode) _startedImport;
    private IReadOnlyDictionary<DateOnly, int> _fileRowsByDay = new Dictionary<DateOnly, int>();
    private bool _isStartingImport;
    private bool _disposed;
    private Guid? _failedJobId;

    [Inject] public required CashTransactionsHttpClient CashTransactionsHttpClient { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required CurrencyImportJobTracker JobTracker { get; set; }

    private IReadOnlyList<ImportJobConflict> LiveConflicts => JobTracker.Conflicts;
    private Guid? ActiveImportJobId => JobTracker.JobId;
    private CurrencyImportJobStatusDto? ActiveJobStatus => JobTracker.Status;
    private string? JobError => JobTracker.Error;

    private CurrencyEntryConflictResolver? _resolverRef;
    private Guid? _publishedJobId;

    protected override int MinimumHeaderCount => 2;
    protected override bool HasMappedPreview => _mappedPreview.Any();
    protected override bool HasImportTarget => _currency is not null;
    protected override bool CanSubmitConflicts => IsReviewReady && !JobTracker.StatusUnavailable && _resolverRef?.AllResolved == true;
    protected override string ConflictActionLabel => _failedJobId.HasValue && _resolverRef?.IsOutdated != true ? "Try again" : "Finish";
    private bool IsReviewReady => ActiveJobStatus?.Status == AsyncImportJobState.CompletedWithConflicts
        || _failedJobId.HasValue && ActiveJobStatus is { Status: AsyncImportJobState.WaitingForResolution } status &&
            status.ProcessedEntries >= status.TotalEntries;
    private string? _reviewOutcome;
    // The server can announce a finished review before the answer to the submitted choices arrives.
    private string CompletionMessage => _reviewOutcome ?? (ActiveJobStatus?.ConflictCount > 0
        ? "Your choices are saved."
        : $"{ActiveJobStatus?.Imported ?? 0} rows saved. No differences to review.");
    protected override bool HasUnresolvedConflicts =>
        ActiveImportJobId.HasValue && LiveConflicts.Any(x => !x.IsResolved && !x.Conflict.IsExactMatch);

    private int UnresolvedConflictCount => Math.Max(0, (ActiveJobStatus?.ConflictCount ?? 0) - (ActiveJobStatus?.ResolvedConflictCount ?? 0));
    private double ImportProgressValue => ActiveJobStatus?.TotalEntries > 0
        ? (double)ActiveJobStatus.ProcessedEntries / ActiveJobStatus.TotalEntries * 100d
        : 0d;
    private bool ShowImportProgress => ActiveJobStatus?.Status is AsyncImportJobState.Queued or AsyncImportJobState.Running
        || ActiveJobStatus?.Status == AsyncImportJobState.WaitingForResolution && !IsReviewReady;
    // A failed job also reports IsCompleted, so it must not count as a successful import.
    private bool CanReturnToTransactions => ActiveImportJobId.HasValue &&
        (ActiveJobStatus?.IsCompleted ?? false) &&
        ActiveJobStatus?.Status != AsyncImportJobState.Failed &&
        string.IsNullOrWhiteSpace(JobError) &&
        UnresolvedConflictCount == 0 &&
        LiveConflicts.All(x => x.IsResolved || x.Conflict.IsExactMatch);
    private bool ShowAsyncImportCompletedMessage => _stepIndex == 2 && CanReturnToTransactions;
    private bool ShowImportFailedActions => _stepIndex == 2 &&
        (JobTracker.JobMissing || ActiveImportJobId.HasValue && ActiveJobStatus?.IsCompleted == true &&
            (ActiveJobStatus.Status == AsyncImportJobState.Failed || !string.IsNullOrWhiteSpace(JobError)));

    protected override bool ShowImportCompletedMessage => ShowAsyncImportCompletedMessage;

    protected override async Task OnInitializedAsync()
    {
        JobTracker.Changed += OnTrackingChanged;
        await LoadCurrenciesAsync();
        // Leaving while the currencies load must not open a connection that nobody closes.
        if (!_disposed && ReviewSession.Cash is var (jobId, currency, fileName, fileRowsByDay))
        {
            _startedImport = (jobId, currency);
            _fileName = fileName;
            _fileRowsByDay = fileRowsByDay;
            _step1Complete = _step2Complete = _step3Complete = true;
            _stepIndex = 2;
            await JobTracker.StartAsync(jobId);
        }
    }

    // An import goes into the pool of one currency, so the wizard asks for it, starting on the user's own.
    private async Task LoadCurrenciesAsync()
    {
        try
        {
            _currencies = [.. (await CurrencyHttpClient.GetAll()).OrderBy(x => x.ShortName)];
            var preferred = SettingsService.GetCurrency();
            OnCurrencySelected(_currencies.FirstOrDefault(x => x.Id == preferred.Id) ?? _currencies.FirstOrDefault());
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load currencies for the import.");
            _erorrs.Add("Could not load the currencies. Reload the page and try again.");
        }
    }

    private void OnCurrencySelected(Currency? currency)
    {
        _currency = currency;
        // A parsed file only counts as a finished step 1 while a currency is selected: the stepper header can jump ahead otherwise.
        _step1Complete = HasImportTarget && _rawPreview.Count != 0;
        if (HasImportTarget) _erorrs.Clear();
    }

    private void OnTrackingChanged() => _ = InvokeAsync(OnTrackingChangedAsync);

    private async Task OnTrackingChangedAsync()
    {
        // The job commits entries while it runs; once it has finished, tell the menu about them (once per job).
        // A failed entry counts too, because an unconfirmed save may have stored it.
        if (ActiveJobStatus is { IsCompleted: true } status && status.Imported + status.Failed > 0 && _publishedJobId != status.JobId)
        {
            _publishedJobId = status.JobId;
            await PublishCommittedImportAsync();
        }
        if (CanReturnToTransactions || JobTracker.JobMissing)
            ReviewSession.Cash = null;
        StateHasChanged();
    }

    protected override Task<(List<string> Headers, List<List<string>> Data)?> ReadCsvAsync(
        string content,
        string delimiter,
        CancellationToken cancellationToken)
    {
        return ImportCurrencyModelReader.Read(content, delimiter, cancellationToken);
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
                case "ContractorDetails":
                    _selectedContractorDetailsHeader = suggestion.OriginalHeaderName;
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
            string.IsNullOrWhiteSpace(_selectedValueChangeHeader))
        {
            _step2Complete = false;
            return;
        }

        try
        {
            _mappedPreview = CurrencyImportMapper
                .MapEntries(
                    _selectedPostingDateHeader,
                    _selectedValueChangeHeader,
                    _selectedContractorDetailsHeader,
                    _selectedDescriptionHeader,
                    _headers,
                    _rawPreview)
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
        if (_isStartingImport)
            return;

        _isStartingImport = true;
        _isImportingData = true;
        try
        {
            _warnings.Clear();
            _failedJobId = null;
            _reviewOutcome = null;
            _resolverRef = null;
            await JobTracker.ResetAsync();

            if (string.IsNullOrEmpty(_uploadedContent))
            {
                _erorrs.Add("No data to import.");
                _step3Complete = false;
                return;
            }

            EnsureRequiredMapping();

            var (headers, data) = await ReadCsvAsync(_uploadedContent, Delimiter, CancellationToken.None)
                ?? throw new Exception("Failed to read data for import.");

            var entries = CurrencyImportMapper
                .MapEntries(
                    _selectedPostingDateHeader!,
                    _selectedValueChangeHeader!,
                    _selectedContractorDetailsHeader,
                    _selectedDescriptionHeader,
                    headers,
                    data)
                .Select(x => new CurrencyEntryImportRecordDto(x.PostingDate, x.ValueChange, x.ContractorDetails, x.Description))
                .ToList();

            if (_currency is not Currency currency)
                throw new InvalidOperationException("Select a currency before importing.");

            var session = ImportStatusMessages.Session;
            var startResponse = await CashTransactionsHttpClient.StartImportAsync(currency.Id, entries);
            if (session != ImportStatusMessages.Session)
                return;
            _fileRowsByDay = entries.CountBy(entry => DateOnly.FromDateTime(entry.PostingDate)).ToDictionary();
            ReviewSession.Cash = (startResponse.JobId, currency.ShortName, _fileName, _fileRowsByDay);
            _startedImport = (startResponse.JobId, currency.ShortName);

            await JobTracker.StartAsync(startResponse.JobId);
            await SaveMappingChoices();
            _step3Complete = true;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Import start failed");
            _erorrs.Add($"Import start failed - {ex.Message}");
            _step3Complete = false;
        }
        finally
        {
            _isImportingData = false;
            _isStartingImport = false;
        }
    }

    public override async Task Clear()
    {
        _failedJobId = null;
        _reviewOutcome = null;
        ReviewSession.Cash = null;
        await JobTracker.ResetAsync();
        await base.Clear();
    }

    protected override void ResetMappingState()
    {
        _selectedPostingDateHeader = null;
        _selectedValueChangeHeader = null;
        _selectedContractorDetailsHeader = null;
        _selectedDescriptionHeader = null;
        _mappedPreview.Clear();
    }

    protected override async Task SubmitConflictsAsync()
    {
        if (!CanSubmitConflicts || _resolverRef is not CurrencyEntryConflictResolver resolver) return;

        await resolver.SubmitAsync();
    }

    private async Task OnResolveFailed(Guid jobId)
    {
        if (_startedImport.JobId != jobId || ActiveImportJobId != jobId) return;

        _failedJobId = jobId;
        await JobTracker.ReloadAfterFailedResolveAsync();
    }

    private void EnsureRequiredMapping()
    {
        if (string.IsNullOrEmpty(_selectedPostingDateHeader))
            throw new Exception("Posting date header is not selected.");

        if (string.IsNullOrEmpty(_selectedValueChangeHeader))
            throw new Exception("Value change header is not selected.");
    }

    private async Task SaveMappingChoices()
    {
        if (string.IsNullOrEmpty(_selectedPostingDateHeader) ||
            string.IsNullOrEmpty(_selectedValueChangeHeader))
            return;

        var mappingItems = new List<HeaderMappingRequestItemDto>
        {
            new(_selectedPostingDateHeader, "PostingDate"),
            new(_selectedValueChangeHeader, "ValueChange")
        };

        if (!string.IsNullOrEmpty(_selectedContractorDetailsHeader))
            mappingItems.Add(new(_selectedContractorDetailsHeader, "ContractorDetails"));

        if (!string.IsNullOrEmpty(_selectedDescriptionHeader))
            mappingItems.Add(new(_selectedDescriptionHeader, "Description"));

        await SaveMappingChoices(
            mappingItems,
            "Mapping choices saved successfully",
            "Failed to save mapping choices");
    }

    internal async Task OnConflictsResolved(IReadOnlyCollection<string> conflictIds)
    {
        _failedJobId = null;
        _reviewOutcome = _resolverRef?.Outcome;
        JobTracker.MarkResolved(conflictIds);
        if (_reviewOutcome is string outcome) ImportStatusMessages.Show(outcome);
        await PublishCommittedImportAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        try
        {
            JobTracker.Changed -= OnTrackingChanged;
            await JobTracker.DisposeAsync();
            DisposePreviewRegeneration();
        }
        catch
        {
            // Best-effort cleanup for component disposal.
        }
    }
}
using FinanceManager.Components.Features.Transactions.Import.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Transactions.Import.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Import.Components;

public abstract class ImportEntriesComponentBase<TComponent> : ComponentBase
{
    private const string _defaultDragClass = "relative rounded-lg border-2 border-dashed pa-4 mud-width-full mud-height-full";

    protected string _dragClass = _defaultDragClass;
    protected List<IBrowserFile> _loadedFiles = [];
    protected List<string> _erorrs = [];
    protected List<string> _warnings = [];
    protected List<List<string>> _rawPreview = [];
    protected List<string> _headers = [];
    protected string? _uploadedContent;
    protected string? _fileName;
    protected long _fileSize;
    protected int _totalRowCount;
    protected bool _isImportingData;
    protected bool PrimaryOperationPending { get; private set; }
    /// <summary>True once the server holds the running import and the page can open it again, so leaving loses nothing.</summary>
    protected bool _canLeaveWhilePending;
    protected int _stepIndex;

    /// <summary>Titles of the three import steps.</summary>
    protected static readonly IReadOnlyList<string> StepTitles = ["Select file", "Map columns", "Review"];
    protected bool _step1Complete;
    protected bool _step2Complete;
    protected bool _step3Complete;

    private CancellationTokenSource? _regenCts;
    private string _delimiterBacking = ",";

    [Inject] protected ImportReviewSession ReviewSession { get; set; } = default!;
    [Inject] protected NavigationManager Navigation { get; set; } = default!;
    [Inject] protected StatusMessages ImportStatusMessages { get; set; } = default!;
    [Inject] public required ILogger<TComponent> Logger { get; set; }
    [Inject] public required CsvHeaderMappingHttpClient MappingHttpClient { get; set; }
    [Inject] public required TransactionDataSynchronizationService DataSynchronization { get; set; }

    /// <summary>Tells the menu (Assets and Liabilities links, Home's welcome check) that imported entries have been committed.</summary>
    protected Task PublishCommittedImportAsync() => DataSynchronization.NotifyTransactionsChangedAsync();

    protected string Delimiter
    {
        get => _delimiterBacking;
        set
        {
            if (value == _delimiterBacking)
                return;

            _delimiterBacking = value;
            ResetPreviewRegeneration();
            _ = RegeneratePreviewFromContentAsync(_regenCts!.Token);
        }
    }

    protected const string ReturnHref = "/Transactions";
    protected const string ReturnText = "Back to Transactions";

    /// <summary>False while the wizard still needs a target (cash before a currency is picked), which keeps the first step from continuing.</summary>
    protected virtual bool HasImportTarget => true;

    protected virtual string ConflictActionLabel => "Begin import";
    protected virtual bool KeepEmptyPreviewColumns => false;
    protected virtual bool PreserveQuotedValues => false;

    protected string PrimaryLabel => _stepIndex switch
    {
        0 => "Continue to mapping",
        1 => "Begin import",
        2 => PrimaryOperationPending ? "Saving…" : ConflictActionLabel,
        _ => "Continue"
    };

    protected bool CanContinue => !PrimaryOperationPending && (_stepIndex switch
    {
        0 => HasImportTarget && _rawPreview.Any() && _headers.Count >= MinimumHeaderCount,
        1 => !_erorrs.Any() && HasMappedPreview,
        2 => CanSubmitConflicts,
        _ => false
    });

    protected bool ShowPrimaryAction => _stepIndex switch
    {
        0 or 1 => true,
        2 => HasUnresolvedConflicts,
        _ => false
    };

    protected bool ShowBackAction => _stepIndex > 0 && _stepIndex < 2 && CanContinue;
    protected virtual bool ShowImportCompletedMessage => _stepIndex == 2 && _step3Complete && !HasUnresolvedConflicts;

    protected abstract int MinimumHeaderCount { get; }
    protected abstract bool HasMappedPreview { get; }
    protected abstract bool CanSubmitConflicts { get; }
    protected abstract bool HasUnresolvedConflicts { get; }
    protected abstract Task<(List<string> Headers, List<List<string>> Data)?> ReadCsvAsync(string content, string delimiter, CancellationToken cancellationToken);
    protected abstract void OnMappingChanged();
    protected abstract void ResetMappingState();
    protected abstract Task ApplySuggestedMappings();
    protected abstract Task BeginImport();
    protected abstract Task SubmitConflictsAsync();

    protected async Task RegeneratePreviewFromContentAsync(CancellationToken cancellationToken = default)
    {
        _erorrs.Clear();
        _headers.Clear();
        _rawPreview.Clear();

        if (string.IsNullOrWhiteSpace(_uploadedContent))
        {
            _step1Complete = false;
            await InvokeAsync(StateHasChanged);
            return;
        }

        try
        {
            var preview = await ImportCsvPreviewReader.ReadAsync(
                _uploadedContent,
                Delimiter,
                cancellationToken,
                KeepEmptyPreviewColumns,
                PreserveQuotedValues);
            if (preview is null)
                return;

            _headers = preview.Headers;
            _rawPreview = preview.RawPreview;
            _totalRowCount = preview.TotalRowCount;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "CsvHelper attempt failed for delimiter {delimiter}", Delimiter);
        }

        if (_headers.Count == 0)
            _erorrs.Add("No headers found in CSV.");

        _step1Complete = HasImportTarget && _rawPreview.Count != 0;

        if (!HasImportTarget)
            _erorrs.Add("Select a currency before continuing.");
        else if (!_step1Complete && _erorrs.Count == 0)
            _erorrs.Add("Step 1 can not be completed - loading files failed.");

        if (_headers.Count > 0)
            await ApplySuggestedMappings();

        await InvokeAsync(StateHasChanged);
    }

    protected async Task UploadFiles(IBrowserFile? file)
    {
        _isImportingData = true;
        _erorrs.Clear();

        if (file is null)
        {
            _erorrs.Add("No file selected.");
            _isImportingData = false;
            return;
        }

        await Clear();

        try
        {
            var readResult = await UploadedCsvFileReader.ReadAsync(file);
            if (!readResult.Success)
            {
                _erorrs.Add(readResult.Error!);
                _isImportingData = false;
                return;
            }

            _loadedFiles = [file];
            _fileName = readResult.FileName;
            _fileSize = readResult.FileSize;
            _uploadedContent = readResult.Content;

            ResetPreviewRegeneration();
            await RegeneratePreviewFromContentAsync(_regenCts!.Token);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to read uploaded file.");
            _erorrs.Add("Failed to read uploaded file.");
        }
        finally
        {
            _isImportingData = false;
        }
    }

    public async Task UploadFiles(InputFileChangeEventArgs e)
    {
        foreach (var file in e.GetMultipleFiles(1))
            await UploadFiles(file);
    }

    public virtual async Task Clear()
    {
        _loadedFiles.Clear();
        _step1Complete = false;
        _step2Complete = false;
        _step3Complete = false;
        _stepIndex = 0;

        _erorrs.Clear();
        _rawPreview.Clear();
        _headers.Clear();
        _warnings.Clear();
        ResetMappingState();

        _uploadedContent = null;
        _fileName = null;
        _fileSize = 0;
        _totalRowCount = 0;

        DisposePreviewRegeneration();
        await Task.CompletedTask;
    }

    protected async Task ApplySuggestedMappings(
        Action<HeaderMappingResultDto> applySuggestion,
        string failureMessage = "Failed to get mapping suggestions")
    {
        try
        {
            if (_headers.Count == 0)
                return;

            var suggestions = await MappingHttpClient.GetSuggestedMappingsAsync(_headers);
            if (suggestions is null || suggestions.Count == 0)
                return;

            foreach (var suggestion in suggestions)
                applySuggestion(suggestion);

            OnMappingChanged();
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, failureMessage);
        }
    }

    protected async Task SaveMappingChoices(
        IReadOnlyCollection<HeaderMappingRequestItemDto> mappingItems,
        string successMessage,
        string failureMessage,
        bool investment = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (mappingItems.Count == 0)
                return;

            await MappingHttpClient.SaveMappingsAsync(new SaveMappingRequestDto(mappingItems.ToList()), investment, cancellationToken);
            Logger.LogInformation(successMessage);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, failureMessage);
        }
    }

    protected void SetDragClass() => _dragClass = $"{_defaultDragClass} mud-border-primary";
    protected void ClearDragClass() => _dragClass = _defaultDragClass;

    protected async Task OnPrimaryClick()
    {
        if (!CanContinue)
            return;

        if (_stepIndex == 0)
        {
            _stepIndex++;
            return;
        }

        PrimaryOperationPending = true;
        _canLeaveWhilePending = false;
        try
        {
            if (_stepIndex == 1)
            {
                _stepIndex = 2;
                await BeginImport();
            }
            else
            {
                await SubmitConflictsAsync();
            }
        }
        finally
        {
            PrimaryOperationPending = false;
            ImportStatusMessages.Settle(this);
        }
    }

    protected void GuardImportNavigation(LocationChangingContext context)
    {
        // An expired session has to reach the login page.
        var isLogin = Navigation.ToAbsoluteUri(context.TargetLocation).AbsolutePath.EndsWith("/login", StringComparison.OrdinalIgnoreCase);
        if (!PrimaryOperationPending || _canLeaveWhilePending || isLogin)
            return;

        context.PreventNavigation();
        ImportStatusMessages.ShowError("The import is still being saved. Leave the page when it is done.", about: this);
    }

    protected void GoToPreviousStep()
    {
        if (_stepIndex > 0)
            _stepIndex--;
    }

    protected async Task OnPreviewInteraction(StepperInteractionEventArgs arg)
    {
        if (arg.Action == StepAction.Complete)
            await ControlStepCompletion(arg);
        else if (arg.Action == StepAction.Activate)
            await ControlStepNavigation(arg);
    }

    protected async Task ControlStepCompletion(StepperInteractionEventArgs arg)
    {
        _erorrs.Clear();

        switch (arg.StepIndex)
        {
            case 0:
                if (!_step1Complete)
                {
                    _erorrs.Add("Can not continue. Select csv file");
                    arg.Cancel = true;
                }
                break;
            case 1:
                if (!_step2Complete)
                    arg.Cancel = true;
                break;
            case 2:
                if (!_step3Complete)
                    arg.Cancel = true;
                break;
        }

        await Task.CompletedTask;
    }

    protected Task ControlStepNavigation(StepperInteractionEventArgs arg)
    {
        if (PrimaryOperationPending || _stepIndex == 2 && HasUnresolvedConflicts)
        {
            arg.Cancel = true;
            return Task.CompletedTask;
        }

        switch (arg.StepIndex)
        {
            case 1:
                if (!_step1Complete)
                    arg.Cancel = true;
                break;
            case 2:
                if (!_step2Complete)
                    arg.Cancel = true;
                break;
            case 3:
                if (!_step3Complete)
                    arg.Cancel = true;
                break;
        }

        return Task.CompletedTask;
    }

    protected void DisposePreviewRegeneration()
    {
        try
        {
            _regenCts?.Cancel();
            _regenCts?.Dispose();
            _regenCts = null;
        }
        catch
        {
        }
    }

    private void ResetPreviewRegeneration()
    {
        DisposePreviewRegeneration();
        _regenCts = new CancellationTokenSource();
    }
}
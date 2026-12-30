using CsvHelper;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Features.Transactions.Import.Readers;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Transactions.Import.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Investments.Components.Import;

public partial class ImportInvestmentTradesComponent : ImportEntriesComponentBase<ImportInvestmentTradesComponent>, IDisposable
{
    [Inject] public required InvestmentTradesHttpClient TradesClient { get; set; }

    private readonly CancellationTokenSource _lifetime = new();
    private Dictionary<string, string> _mapping = [];
    private List<InvestmentTradeImportRow> _mappedPreview = [];
    private InvestmentImportJobStatus? _status;
    private Guid? _jobId;
    private IReadOnlyList<ImportConflictReview.Day> _reviewDays = [];
    private readonly Dictionary<(DateOnly Date, int Partition), bool> _tradeChoices = [];
    private string? _operationError;
    private int _publishedCount;
    // The preview whose mapping the user edited; a suggestion that arrives late must not overwrite their choice.
    private List<string>? _editedHeaders;
    // The mapping that produced the submitted rows, saved once the job completes (also when Refresh status recovers it).
    private List<HeaderMappingRequestItemDto>? _pendingMappingSave;

    protected override int MinimumHeaderCount => InvestmentImportMapper.Fields.Count(x => x.Required);
    protected override bool KeepEmptyPreviewColumns => true;
    protected override bool PreserveQuotedValues => true;
    protected override bool HasMappedPreview => _mappedPreview.Count != 0;
    protected override bool HasUnresolvedConflicts => _status?.Conflicts.Count > 0;
    protected override bool CanSubmitConflicts => HasUnresolvedConflicts && !_isImportingData;
    protected override string ConflictActionLabel => _operationError is null ? "Finish" : "Try again";

    protected override async Task OnInitializedAsync()
    {
        if (ReviewSession.Investment is var (jobId, fileName))
        {
            _jobId = jobId;
            _fileName = fileName;
            _step1Complete = _step2Complete = true;
            _stepIndex = 2;
            await RefreshStatusAsync();
        }
    }

    protected override Task<(List<string> Headers, List<List<string>> Data)?> ReadCsvAsync(
        string content, string delimiter, CancellationToken cancellationToken) =>
        ImportStockModelReader.Read(content, delimiter, cancellationToken, preserveQuotedValues: true);

    protected override async Task ApplySuggestedMappings()
    {
        var headers = _headers;
        List<HeaderMappingResultDto> suggestions = [];
        try
        {
            suggestions = await MappingHttpClient.GetSuggestedMappingsAsync(headers, investment: true, cancellationToken: _lifetime.Token) ?? [];
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Failed to get investment CSV mapping suggestions.");
        }

        if (!ReferenceEquals(headers, _headers) || ReferenceEquals(headers, _editedHeaders) || _lifetime.IsCancellationRequested)
            return;

        _mapping = InvestmentImportMapper.SuggestMappings(headers, suggestions);
        OnMappingChanged();
    }

    protected override void OnMappingChanged()
    {
        _erorrs.Clear();
        _mappedPreview.Clear();
        _step2Complete = false;
        if (InvestmentImportMapper.Fields.Any(field => field.Required
            && string.IsNullOrWhiteSpace(_mapping.GetValueOrDefault(field.Name))))
            return;

        var (rows, errors) = InvestmentImportMapper.Map(_mapping, _headers, _rawPreview);
        _mappedPreview = rows;
        _erorrs.AddRange(errors);
        _step2Complete = errors.Count == 0 && rows.Count > 0;
    }

    protected override async Task BeginImport()
    {
        await RunImportOperation(async ct =>
        {
            var csv = await ImportStockModelReader.Read(_uploadedContent!, Delimiter, ct, strict: true, preserveQuotedValues: true)
                ?? throw new FormatException("No trades were read from the CSV.");
            var (rows, errors) = InvestmentImportMapper.Map(_mapping, csv.Headers, csv.Data);
            if (errors.Count != 0)
            {
                _erorrs.AddRange(errors);
                return;
            }

            var submittedMapping = _mapping.Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
                .Select(pair => new HeaderMappingRequestItemDto(pair.Value, pair.Key)).ToList();
            var session = ImportStatusMessages.Session;
            _status = await TradesClient.StartImportAsync(rows, ct);
            if (session != ImportStatusMessages.Session)
                return;
            _jobId = _status.JobId;
            ReviewSession.Investment = (_status.JobId, _fileName);
            _canLeaveWhilePending = true;
            _pendingMappingSave = submittedMapping;
            await WaitForJobAsync(ct);
        });
    }

    protected override Task SubmitConflictsAsync()
    {
        if (!CanSubmitConflicts || _status is not { } review)
            return Task.CompletedTask;

        var rows = _tradeChoices.Where(pair => pair.Value).Select(pair => pair.Key.Partition).ToArray();
        return RunImportOperation(async ct =>
        {
            _status = await TradesClient.ResolveImportAsync(review.JobId, rows, ct);
            await WaitForJobAsync(ct);
            if (_status.Failed == 0 && _status.Errors.Count == 0 && _status.Conflicts.Count == 0)
                // A chosen trade is skipped when it was saved elsewhere since the preview.
                ImportStatusMessages.Show((_status.Imported - review.Imported) switch
                {
                    <= 0 => "No trades added.",
                    1 => "Added 1 trade.",
                    var added => $"Added {added} trades."
                });
        });
    }

    private Task RefreshStatusAsync() => RunImportOperation(async ct =>
    {
        _status = await TradesClient.GetImportStatusAsync(_jobId!.Value, ct);
        await WaitForJobAsync(ct);
    });

    private async Task WaitForJobAsync(CancellationToken ct)
    {
        while (!_status!.IsComplete)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            _status = await TradesClient.GetImportStatusAsync(_status.JobId, ct);
        }

        _step3Complete = true;
        if (_status.Conflicts.Count == 0) ReviewSession.Investment = null;
        if (_pendingMappingSave is { } mappingToSave)
        {
            _pendingMappingSave = null;
            await SaveMappingChoices(mappingToSave, "Investment mapping choices saved successfully",
                "Failed to save investment mapping choices", investment: true, cancellationToken: ct);
        }

        _reviewDays = _status.Conflicts.OrderBy(conflict => conflict.Row.TradeDate).ThenBy(conflict => conflict.Row.RowNumber)
            .Select(conflict => new ImportConflictReview.Day(conflict.Row.TradeDate, [FormatTrade(conflict.Row)],
                [FormatSavedTrades(conflict)], Partition: conflict.Row.RowNumber)).ToArray();
        foreach (var conflict in _status.Conflicts)
            _tradeChoices.TryAdd((conflict.Row.TradeDate, conflict.Row.RowNumber), conflict.ExistingOccurrences == 0);

        // A failed trade counts too, because an unconfirmed save may have stored it.
        if (_status.Imported + _status.Failed > _publishedCount)
        {
            _publishedCount = _status.Imported + _status.Failed;
            await PublishCommittedImportAsync();
        }
    }

    private async Task RunImportOperation(Func<CancellationToken, Task> operation)
    {
        if (_isImportingData)
            return;

        _isImportingData = true;
        _operationError = null;
        _erorrs.Clear();
        try
        {
            await operation(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (CsvHelperException ex)
        {
            _operationError = $"Check CSV row {ex.Context?.Parser?.Row}: use the selected delimiter, quote text with delimiters, and match the header column count.";
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Investment CSV import request failed.");
            _operationError = ex is HttpRequestException or FormatException
                ? ex.Message
                : "The investment import could not continue. Try again.";
        }
        finally
        {
            _isImportingData = false;
        }
    }

    private void SetMapping(string field, string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
            _mapping.Remove(field);
        else
            _mapping[field] = header;
        _editedHeaders = _headers;
        OnMappingChanged();
    }

    private void SelectReviewChoice(bool useFile)
    {
        foreach (var day in _reviewDays) _tradeChoices[day.Key] = useFile;
    }

    private void SelectTrade(((DateOnly Date, int Partition) Key, bool UseFile) choice) =>
        _tradeChoices[choice.Key] = choice.UseFile;

    private static ImportConflictReview.Row FormatTrade(InvestmentTradeImportRow row)
    {
        var detail = $"{row.Type} {FormatQuantity(row.Quantity)} at {MoneyFormatter.FormatPrecise(row.UnitPrice, row.Currency)}";
        if (row.Fee is decimal fee)
            detail += $" · Fee {MoneyFormatter.FormatPrecise(fee, row.Currency)}";
        if (!string.IsNullOrWhiteSpace(row.Notes))
            detail += $" · {row.Notes}";

        return new($"Row {row.RowNumber} · {row.Instrument} {row.ExchangeMic}", detail);
    }

    private static ImportConflictReview.Row FormatSavedTrades(InvestmentImportConflict conflict) =>
        new($"Row {conflict.Row.RowNumber} · {conflict.ExistingOccurrences switch
        {
            0 => "No identical trades",
            1 when conflict.Row.UnitPrice == 0 => "Possible match without the unit price",
            1 => "1 identical trade already recorded",
            var count => $"{count} identical trades already recorded"
        }}");

    private void BackToMapping()
    {
        GoToPreviousStep();
        _operationError = null;
        OnMappingChanged();
    }

    private Task PreviewInteractionAsync(StepperInteractionEventArgs args)
    {
        if (_isImportingData || _status is not null || (args.Action == StepAction.Activate && args.StepIndex == 2))
        {
            args.Cancel = true;
            return Task.CompletedTask;
        }

        return OnPreviewInteraction(args);
    }

    protected override void ResetMappingState()
    {
        _mapping.Clear();
        _mappedPreview.Clear();
        _reviewDays = [];
        _tradeChoices.Clear();
        _status = null;
        _jobId = null;
        ReviewSession.Investment = null;
        _operationError = null;
        _publishedCount = 0;
        _editedHeaders = null;
        _pendingMappingSave = null;
    }

    public void Dispose()
    {
        DisposePreviewRegeneration();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
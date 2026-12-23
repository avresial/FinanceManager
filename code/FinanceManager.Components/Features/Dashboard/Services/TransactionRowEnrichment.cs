using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Services;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Services;

/// <summary>
/// Loads what transaction rows need beyond the feed, after the rows have painted: bond definitions for the bond
/// valuation details and the valuations of the listed purchases (the only trades the row values). Owned by one
/// surface, the Transactions page or the Transaction log card. Failures leave the rows on their fallbacks.
/// </summary>
internal sealed class TransactionRowEnrichment(BondDetailsHttpClient bondDetailsClient, InvestmentValuationHttpClient valuationClient,
    ISettingsService settingsService, ILogger logger) : IDisposable
{
    private readonly BondDetailsRequestLoader _bondDetailsLoader = new(id => bondDetailsClient.GetById(id));
    private readonly Dictionary<int, BondDetails> _bondDetails = [];
    private readonly Dictionary<long, InvestmentTransactionValuationDto> _valuations = [];
    private CancellationTokenSource _cts = new();
    // Cancelling bumps the generation, so replies for the previous rows are dropped.
    private int _generation;

    public IReadOnlyDictionary<int, BondDetails> BondDetails => _bondDetails;
    public IReadOnlyDictionary<long, InvestmentTransactionValuationDto> Valuations => _valuations;

    /// <summary>Stops loads still in flight but keeps what the rows on screen already show.</summary>
    public void Cancel()
    {
        _generation++;
        _cts.Cancel();
        _cts.Dispose();
        _cts = new CancellationTokenSource();
    }

    /// <summary>Also forgets the valuations, for rows that are about to be replaced. Bond definitions stay.</summary>
    public void Reset()
    {
        Cancel();
        _valuations.Clear();
    }

    /// <summary>Returns false when the items need nothing that is not already loaded, so there is nothing to render again.</summary>
    public async Task<bool> LoadAsync(IReadOnlyList<TransactionHistoryItem> items)
    {
        var generation = _generation;
        var token = _cts.Token;

        var bondDetailsIds = items.OfType<BondTransactionHistoryItem>().Select(item => item.Entry.BondDetailsId)
            .Distinct().Where(id => !_bondDetails.ContainsKey(id)).ToList();
        // Trades are valued as the owner's pooled holdings, so a purchase counts whether or not it is linked to an account.
        var buyIds = items.OfType<InvestmentTransactionHistoryItem>()
            .Where(item => item.Transaction.Type == InvestmentTransactionTypeDto.Buy)
            .Select(item => item.Transaction.Id)
            .ToList();
        if (bondDetailsIds.Count == 0 && buyIds.Count == 0) return false;

        var bondTask = LoadBondDetailsAsync(bondDetailsIds);
        var valuationTask = LoadValuationsAsync(buyIds, token);
        await Task.WhenAll(bondTask, valuationTask);

        foreach (var details in bondTask.Result)
            _bondDetails[details.Id] = details;
        if (generation == _generation)
            foreach (var valuation in valuationTask.Result)
                _valuations[valuation.TransactionId] = valuation;
        return true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    // Each definition loads on its own, so one failed lookup leaves the other bond rows' details intact.
    private async Task<List<BondDetails>> LoadBondDetailsAsync(IReadOnlyCollection<int> ids)
    {
        var details = await Task.WhenAll(ids.Select(async id =>
        {
            try
            {
                return await _bondDetailsLoader.LoadAsync(id);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to load bond details {BondDetailsId} for the transaction rows.", id);
                return null;
            }
        }));
        return [.. details.OfType<BondDetails>()];
    }

    private async Task<List<InvestmentTransactionValuationDto>> LoadValuationsAsync(
        IReadOnlyCollection<long> buyIds, CancellationToken cancellationToken)
    {
        if (buyIds.Count == 0) return [];
        try
        {
            var currency = await settingsService.GetCurrencyAsync();
            return [.. await valuationClient.GetTransactionValuationsAsync(currency.Id, buyIds, cancellationToken)];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load transaction valuations for the transaction rows.");
            return [];
        }
    }
}
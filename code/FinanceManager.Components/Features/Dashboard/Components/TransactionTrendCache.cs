using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Components;

// Owned by the page. Store the task so concurrent expansions share the same request.
public sealed class TransactionTrendCache : IDisposable
{
    private readonly Dictionary<(int User, string Currency, DateTime Start), Task<double[]?>> _windows = [];
    private readonly TransactionLogHttpClient _client;
    private readonly TransactionDataSynchronizationService _changes;
    private readonly ILogger _logger;

    // Subscription and disposal must have the same lifetime as the page.
    public TransactionTrendCache(TransactionLogHttpClient client, TransactionDataSynchronizationService changes, ILogger logger)
    {
        _client = client;
        _logger = logger;
        _changes = changes;
        _changes.TransactionsChanged += _windows.Clear;
    }

    public void Dispose() => _changes.TransactionsChanged -= _windows.Clear;

    /// <param name="retryFailed">Ask again when the stored request ended without a series, for example when a row is reopened.</param>
    public Task<double[]?> GetAsync(int user, string currency, DateTime start, bool retryFailed = false)
    {
        var key = (user, currency, start);
        if (!_windows.TryGetValue(key, out var request) || (retryFailed && request is { IsCompletedSuccessfully: true, Result: null }))
            _windows[key] = request = FetchAsync(user, currency, start);
        return request;
    }

    private async Task<double[]?> FetchAsync(int user, string currency, DateTime start)
    {
        try
        {
            var response = await _client.GetCashBalance(user, start, start.AddDays(14).AddTicks(-1), [currency]);
            if (response.Series.Count == 0) return null;
            // The endpoint omits inactive days. Carry the last daily close forward.
            var daily = new decimal[14];
            var index = 0;
            for (int i = 0; i < daily.Length; i++)
            {
                while (index + 1 < response.Series.Count && response.Series[index + 1].Date.Date <= start.AddDays(i))
                    index++;
                daily[i] = response.Series[index].Balance;
            }
            return TransactionTrendPlot.Smooth(daily);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Balance trend unavailable");
            return null;
        }
    }
}
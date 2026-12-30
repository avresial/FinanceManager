using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;

namespace FinanceManager.Application.MoneyFlow.Balances;

public class BalanceService(IEnumerable<IBalanceServiceTyped> typedBalanceServices) : IBalanceService
{
    private static readonly TimeSpan _oneDay = TimeSpan.FromDays(1);
    public Task<List<TimeSeriesModel>> GetInflow(int userId, Currency currency, DateTime start, DateTime end) =>
        Aggregate(service => service.GetInflow(userId, currency, start, end));

    public Task<List<TimeSeriesModel>> GetOutflow(int userId, Currency currency, DateTime start, DateTime end) =>
        Aggregate(service => service.GetOutflow(userId, currency, start, end));

    public Task<List<TimeSeriesModel>> GetNetCashFlow(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default) =>
        Aggregate(service => service.GetNetCashFlow(userId, currency, start, end, skippedCurrencies, cancellationToken), cancellationToken);

    internal Task<List<TimeSeriesModel>> GetNetCashFlow(int userId, Currency currency, DateTime start, DateTime end,
        ISet<string>? skippedCurrencies, CancellationToken cancellationToken, DashboardCashReads cashReads) =>
        Aggregate(service => service is CurrencyBalanceService cash
            ? cash.GetNetCashFlow(userId, currency, start, end, skippedCurrencies, cancellationToken, cashReads)
            : service.GetNetCashFlow(userId, currency, start, end, skippedCurrencies, cancellationToken), cancellationToken);

    public Task<List<TimeSeriesModel>> GetCapital(int userId, Currency currency, DateTime start, DateTime end) =>
        Aggregate(service => service.GetCapital(userId, currency, start, end));

    public Task<List<TimeSeriesModel>> GetClosingBalance(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default) =>
        Aggregate(service => service.GetClosingBalance(userId, currency, start, end, skippedCurrencies, cancellationToken));

    internal Task<List<TimeSeriesModel>> GetClosingBalance(int userId, Currency currency, DateTime start, DateTime end,
        ISet<string>? skippedCurrencies, CancellationToken cancellationToken, DashboardCashReads cashReads) =>
        Aggregate(service => service is CurrencyBalanceService cash
            ? cash.GetClosingBalance(userId, currency, start, end, skippedCurrencies, cancellationToken, cashReads)
            : service.GetClosingBalance(userId, currency, start, end, skippedCurrencies, cancellationToken));

    private async Task<List<TimeSeriesModel>> Aggregate(Func<IBalanceServiceTyped, Task<List<TimeSeriesModel>>> getter, CancellationToken cancellationToken = default)
    {
        Dictionary<DateTime, TimeSeriesModel> aggregated = [];

        cancellationToken.ThrowIfCancellationRequested();
        foreach (var service in typedBalanceServices)
        {
            var points = await getter(service);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var point in points)
            {
                if (!aggregated.TryGetValue(point.DateTime, out var total))
                    aggregated[point.DateTime] = total = new(point.DateTime, 0m);

                total.Value += point.Value;
                total.IsPriced &= point.IsPriced;
                if (point.MissingBonds.Count > 0)
                    total.MissingBonds = [.. total.MissingBonds.Concat(point.MissingBonds).Distinct()];
            }
        }

        return [.. aggregated.Values.OrderBy(point => point.DateTime)];
    }
}
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Portfolio.Models;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Shared.Components.Charts;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Portfolio.Components;

public partial class InvestmentsValueCardContainer
{
    [Parameter] public DateTime StartDateTime { get; set; }
    [Parameter] public DateTime EndDateTime { get; set; }
    [Inject] public required UserSettingsService UserSettings { get; set; }
    [Inject] public required InvestmentValuationHttpClient Valuation { get; set; }
    [Inject] public required AssetsHttpClient AssetsClient { get; set; }
    [Inject] public required InvestmentTradesHttpClient Trades { get; set; }

    protected override Task OnParametersSetAsync() => Reload();
    private Task Reload() => Refresh(StartDateTime.Date, EndDateTime);

    protected override async Task<(string Key, Func<Task<InvestmentsValueModel>> Fetch)> GetRequestAsync(int userId, DateTime start, DateTime end)
    {
        var currency = await UserSettings.GetCurrencyAsync();
        var benchmark = await UserSettings.GetBenchmarkAsync();
        var benchmarkName = benchmark?.Ticker ?? "Capital + inflation";
        var key = $"investments-value:v4:{userId}:{currency.Id}:{benchmark?.ListingId.ToString() ?? "inflation"}";
        return (key, Fetch);

        async Task<InvestmentsValueModel> Fetch()
        {
            var value = Valuation.GetValueSeriesAsync(currency.Id, start, end, requireSuccess: true);
            var benchmarkValues = Valuation.GetBenchmarkSeriesAsync(currency.Id, start, end, benchmark?.ListingId);
            var capital = Valuation.GetCapitalSeriesAsync(currency.Id, start, end);
            var appreciation = AssetsClient.GetInvestmentGainLossAsync(userId, currency, end);
            // The Holdings card's reader: position presence must not depend on whether a price or FX rate exists.
            var holdings = Trades.GetHoldingsAsync(DateOnly.FromDateTime(end));
            await Task.WhenAll(value, benchmarkValues, capital, appreciation, holdings);
            var gain = await appreciation;
            var shadow = await benchmarkValues;
            List<TimeSeriesOverlay> overlays = [new("Capital", ChartHelper.EnsureSeriesEndsAt(Ordered(await capital), end), CardChartColors.Capital)];
            // A line without points would still be named in the legend.
            if (shadow.Values.Count > 0) overlays.Add(new(benchmarkName, Ordered(shadow.Values), CardChartColors.Benchmark));
            return new InvestmentsValueModel([.. Ordered(await value).SkipWhile(p => p.Value == 0 && gain?.UnpricedInstrumentsCount is not > 0)],
                overlays,
                gain?.CurrentValue ?? 0m, gain?.CostBasis ?? 0m, currency.ShortName, benchmarkName,
                (await holdings).Count(h => h.Units != 0), gain?.UnpricedInstrumentsCount ?? 0, gain?.ExcludedInstrumentsCount ?? 0,
                shadow.UnavailableReason);
        }
    }

    // Position presence drives the empty caption; price availability only decides whether a cost basis can be shown.
    private string? Caption => Model switch
    {
        null => null,
        { HasOpenPositions: false } => "No open positions",
        { HasCostBasis: false } => "Cost basis unavailable",
        var m => $"Cost basis {MoneyFormatter.Format(m.CostBasis, m.Currency)}"
    };

    private static List<TimeSeriesModel> Ordered(IReadOnlyDictionary<DateTime, decimal> series) =>
        [.. series.OrderBy(p => p.Key).Select(p => new TimeSeriesModel(p.Key, p.Value))];
}
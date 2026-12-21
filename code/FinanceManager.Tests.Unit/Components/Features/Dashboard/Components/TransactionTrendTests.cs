using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Transactions.Investments.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Tests.Unit.Components.Features.Transactions;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using System.Globalization;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components;

public class TransactionTrendTests
{
    [Fact]
    public async Task EachSvg_ReferencesItsOwnGradientsAndMask()
    {
        await using var context = new BunitContext();
        var plot = TransactionTrendPlot.Create([1, 2, 3], 1);
        var first = context.Render<TransactionTrend>(p => p.Add(x => x.Plot, plot));
        var second = context.Render<TransactionTrend>(p => p.Add(x => x.Plot, plot));
        var ids = first.FindAll("defs [id]").Select(element => element.Id!).ToList();
        Assert.Equal(4, ids.Distinct().Count());
        foreach (var id in ids)
        {
            Assert.Matches("^trend[0-9a-f]{32}[a-z]+$", id);
            Assert.Contains($"url(#{id})", first.Markup);
            Assert.DoesNotContain(id, second.Markup);
        }
    }

    [Fact]
    public void Smoothing_BlendsNeighboursSymmetrically()
    {
        var values = TransactionTrendPlot.Smooth([0, 0, 100, 0, 0]);
        Assert.Equal(values[0], values[^1], 8);
        Assert.Equal(values[1], values[^2], 8);
        Assert.InRange(values[2], 29, 30);
        Assert.True(values[0] < values[1] && values[1] < values[2]);
    }

    [Fact]
    public void Cubic_ControlPointsStayInsideEachInterval_AndUseInvariantDecimals()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
            var plot = TransactionTrendPlot.Create([1, 2, 10, 10, 3], 1);
            Assert.Equal("62.5", plot.X);
            Assert.Equal("30", plot.Y);
            Assert.DoesNotContain(",", plot.Path);
            double start = 33;
            foreach (var segment in plot.Path.Split('C').Skip(1))
            {
                var coords = segment.Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
                var end = coords[5];
                Assert.InRange(coords[1], Math.Min(start, end), Math.Max(start, end));
                Assert.InRange(coords[3], Math.Min(start, end), Math.Max(start, end));
                start = end;
            }
            Assert.Equal(4, plot.Path.Count(c => c == 'C'));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(0, "0", "0", "0.65", "0.35")]
    [InlineData(2, "0.5", "0.35", "0.65", "0.5")]
    [InlineData(4, "1", "0.35", "1", "0.65")]
    public void Fades_KeepTheLineUpToTheDot_AndTheAreaAwayFromBothEnds(int marker, string stop, string start, string end, string peak)
    {
        var plot = TransactionTrendPlot.Create([1, 2, 3, 4, 5], marker);
        Assert.Equal((stop, start, end, peak), (plot.Stop, plot.Start, plot.End, plot.Peak));
    }

    [Fact]
    public async Task CashWindows_CarryForwardSparseBalances_ShareByCurrencyAndInvalidateOnSave()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var handler = new RecordingHttpHandler(_ => new()
        {
            Content = JsonContent.Create(new TransactionCashBalanceDto([], [new(start, 5), new(start.AddDays(13), 10)]))
        });
        var changes = new TransactionDataSynchronizationService();
        using var cache = new TransactionTrendCache(new(handler.CreateClient()), changes, NullLogger.Instance);
        var first = cache.GetAsync(1, "PLN", start);
        Assert.Same(first, cache.GetAsync(1, "PLN", start));
        Assert.Equal(TransactionTrendPlot.Smooth([.. Enumerable.Repeat(5m, 13), 10m]), await first);
        Assert.Single(handler.Requests);
        await cache.GetAsync(1, "USD", start);
        await cache.GetAsync(1, "PLN", start.AddDays(1));
        await changes.NotifyTransactionsChangedAsync();
        await cache.GetAsync(1, "PLN", start);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task TradeTrend_IsLazyAndRequiresThreePricesForSameCurrencyAndTicker()
    {
        await using var context = new BunitContext();
        context.Services.AddMudServices();
        static InvestmentTransactionHistoryItem Trade(int id, string ticker = "ETF", string currency = "USD") =>
            new(new(id, 1, 1, InvestmentTransactionTypeDto.Buy, 2, id, currency, new(2026, 1, id), 1, "note", ticker));
        var first = Trade(1);
        TransactionHistoryItem[] items = [first, Trade(2), Trade(3, "OTHER"), Trade(4, currency: "EUR")];
        var cut = context.Render<InvestmentTransactionRow>(p => p.Add(x => x.Transaction, first.Transaction).Add(x => x.LoadedItems, items));
        Assert.Empty(cut.FindAll(".feed-extra"));
        cut.Find("button.feed-summary").Click();
        Assert.Empty(cut.FindAll(".feed-trend"));
        cut.Render(p => p.Add(x => x.LoadedItems, [.. items, Trade(5)]));
        Assert.Single(cut.FindAll(".feed-trend circle"));
        Assert.Contains("Fee", cut.Find(".feed-extra").TextContent);
        Assert.Contains("note", cut.Find(".feed-extra").TextContent);
    }
}
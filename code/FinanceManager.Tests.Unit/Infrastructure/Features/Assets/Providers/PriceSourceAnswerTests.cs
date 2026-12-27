using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Infrastructure.Features.Assets.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Assets.Providers;

/// <summary>What each source answers when it has no prices, read from invented responses.</summary>
[Trait("Category", "Unit")]
public class PriceSourceAnswerTests
{
    private const string _key = "INVENTED-KEY";
    private static readonly DateTime _start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2024, 1, 31, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(MarketDataProvider.AlphaVantage, 200, """{"Information":"Spread out your requests (1 request per second). The rate limit is 25 requests per day."}""", StockPriceSeriesStatus.RateLimited, 2)]
    [InlineData(MarketDataProvider.AlphaVantage, 200, """{"Information":"Key INVENTED-KEY: our rate limit is 25 requests per day."}""", StockPriceSeriesStatus.RateLimited, null)]
    [InlineData(MarketDataProvider.AlphaVantage, 200, """{"Error Message":"Invalid API call."}""", StockPriceSeriesStatus.Rejected, null)]
    [InlineData(MarketDataProvider.AlphaVantage, 200, """{"Time Series (Daily)":{}}""", StockPriceSeriesStatus.Ok, null)]
    [InlineData(MarketDataProvider.AlphaVantage, 500, "", StockPriceSeriesStatus.Failed, null)]
    [InlineData(MarketDataProvider.TwelveData, 200, """{"code":429,"status":"error","message":"You have run out of API credits for the current minute."}""", StockPriceSeriesStatus.RateLimited, 60)]
    [InlineData(MarketDataProvider.TwelveData, 429, """{"code":429,"status":"error","message":"You have run out of API credits for the day."}""", StockPriceSeriesStatus.RateLimited, null)]
    [InlineData(MarketDataProvider.TwelveData, 200, """{"code":404,"status":"error","message":"symbol not found"}""", StockPriceSeriesStatus.Rejected, null)]
    [InlineData(MarketDataProvider.AlphaVantage, 200, """{"Error Message":"the parameter apikey is invalid or missing."}""", StockPriceSeriesStatus.Unavailable, null)]
    [InlineData(MarketDataProvider.TwelveData, 200, """{"code":400,"status":"error","message":"No data is available on the specified dates."}""", StockPriceSeriesStatus.Ok, null)]
    [InlineData(MarketDataProvider.TwelveData, 400, """{"code":400,"status":"error","message":"No data is available on the specified dates."}""", StockPriceSeriesStatus.Ok, null)]
    [InlineData(MarketDataProvider.TwelveData, 401, "{}", StockPriceSeriesStatus.Failed, null)]
    [InlineData(MarketDataProvider.TwelveData, 200, """{"status":"ok"}""", StockPriceSeriesStatus.Ok, null)]
    [InlineData(MarketDataProvider.Eodhd, 429, "", StockPriceSeriesStatus.RateLimited, 60)]
    [InlineData(MarketDataProvider.Eodhd, 402, "", StockPriceSeriesStatus.RateLimited, null)]
    [InlineData(MarketDataProvider.Eodhd, 404, "", StockPriceSeriesStatus.Rejected, null)]
    [InlineData(MarketDataProvider.Eodhd, 200, "not json", StockPriceSeriesStatus.Failed, null)]
    [InlineData(MarketDataProvider.Eodhd, 200, "[]", StockPriceSeriesStatus.Ok, null)]
    public async Task EmptyAnswer_TellsWhy(MarketDataProvider provider, int code, string body, StockPriceSeriesStatus expected, int? retrySeconds)
    {
        var series = await Read(Source(provider, code, body));

        Assert.Equal(expected, series.Status);
        Assert.Equal(retrySeconds, series.RetryAfter?.TotalSeconds);
        Assert.Empty(series.Prices);
    }

    [Theory]
    [InlineData(MarketDataProvider.AlphaVantage)]
    [InlineData(MarketDataProvider.TwelveData)]
    [InlineData(MarketDataProvider.Eodhd)]
    public async Task SourceWithoutKey_IsUnavailable(MarketDataProvider provider) =>
        Assert.Equal(StockPriceSeriesStatus.Unavailable, (await Read(Source(provider, 200, "[]", key: ""))).Status);

    [Fact]
    public async Task LocalMinuteBudget_TellsWhenTheNextCreditIsFree()
    {
        var options = Options.Create(new TwelveDataOptions { PerMinuteCreditLimit = 1, DailyCreditLimit = 2 });
        var budget = new TwelveDataCreditBudget(options);
        var now = new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.True(budget.TryConsume(now, out _));
        Assert.False(budget.TryConsume(now.AddSeconds(20), out var retryAfter));
        Assert.Equal(TimeSpan.FromSeconds(40), retryAfter);
        Assert.True(budget.TryConsume(now.AddSeconds(60), out _));
        Assert.False(budget.TryConsume(now.AddSeconds(180), out retryAfter));
        Assert.Null(retryAfter);

        var source = Source(MarketDataProvider.TwelveData, 200, """{"status":"ok"}""", options: options);
        await Read(source);
        var series = await Read(source);
        Assert.Equal(StockPriceSeriesStatus.RateLimited, series.Status);
        Assert.InRange(series.RetryAfter!.Value, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task AlphaVantageLimitText_IsLoggedWithoutTheKey()
    {
        var logger = new Mock<ILogger>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(logger.Object);

        await Read(Source(MarketDataProvider.AlphaVantage, 200, """{"Information":"Key INVENTED-KEY: our rate limit is 25 requests per day."}""", factory: factory.Object));

        var texts = logger.Invocations.Where(call => call.Method.Name == nameof(ILogger.Log)).Select(call => call.Arguments[2]?.ToString() ?? "").ToList();
        Assert.Contains(texts, text => text.Contains("25 requests per day", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, text => text.Contains(_key, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FallbackSource_AsksOnlyTheChosenProviderAndReportsAFailure()
    {
        var broken = new Mock<IStockPriceSource>();
        broken.Setup(x => x.Provider).Returns(MarketDataProvider.Eodhd);
        broken.Setup(x => x.Name).Returns("Broken");
        broken.Setup(x => x.ReadDailySeries(It.IsAny<MarketDataProvider>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(),
            It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("invented"));
        var chain = new FallbackStockPriceSource([broken.Object], NullLogger<FallbackStockPriceSource>.Instance);

        Assert.Equal(StockPriceSeriesStatus.Failed, (await Read((MarketDataProvider.Eodhd, chain))).Status);
        Assert.Equal(StockPriceSeriesStatus.Unavailable, (await Read((MarketDataProvider.TwelveData, chain))).Status);
    }

    private static Task<StockPriceSeries> Read((MarketDataProvider Provider, IStockPriceSource Source) asked) =>
        asked.Source.ReadDailySeries(asked.Provider, "TEST", "", _start, _end, new(1, "USD", "$"), TestContext.Current.CancellationToken);

    private static (MarketDataProvider, IStockPriceSource) Source(
        MarketDataProvider provider, int code, string body, string key = _key, IOptions<TwelveDataOptions>? options = null, ILoggerFactory? factory = null)
    {
        HttpClient http = new(new FixedAnswer(code, body));
        var config = new Mock<IExternalServiceConfigService>();
        config.Setup(x => x.GetServiceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExternalServiceConfiguration { BaseUrl = "https://prices.invalid", ApiKey = key, IsEnabled = true });
        factory ??= NullLoggerFactory.Instance;
        options ??= Options.Create(new TwelveDataOptions());
        return (provider, provider switch
        {
            MarketDataProvider.AlphaVantage => new AlphaVantageClient(http, factory.CreateLogger<AlphaVantageClient>(), config.Object, new()),
            MarketDataProvider.TwelveData => new TwelveDataClient(http, factory.CreateLogger<TwelveDataClient>(), options, config.Object, new(options)),
            _ => new EodhdClient(http, factory.CreateLogger<EodhdClient>(), config.Object)
        });
    }

    private sealed class FixedAnswer(int code, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body) });
    }
}
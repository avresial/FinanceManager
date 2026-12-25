using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Infrastructure.Features.Assets.Providers;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Assets.Providers;

[Collection("Infrastructure")]
[Trait("Category", "Unit")]
public class OpenFigiClientTests
{
    private static IExternalServiceConfigService CreateConfigService(string apiKey = "", bool isEnabled = true)
    {
        var config = new ExternalServiceConfiguration
        {
            ServiceName = "OpenFigi",
            BaseUrl = "https://api.openfigi.com/v3",
            ApiKey = apiKey,
            IsEnabled = isEnabled,
        };
        return new StubExternalServiceConfigService(config);
    }

    private OpenFigiClient CreateClient(MockHttpMessageHandler handler, string apiKey = "", bool isEnabled = true)
    {
        var httpClient = new HttpClient(handler);
        var logger = LoggerFactory.Create(b => { }).CreateLogger<OpenFigiClient>();
        return new OpenFigiClient(httpClient, logger, CreateConfigService(apiKey, isEnabled));
    }

    [Fact]
    public async Task Mapping_WhenDisabled_SkipsAllRequests()
    {
        var handler = new MockHttpMessageHandler(response: """[{"data":[{"ticker":"TEST","figi":"BBG000TEST01"}]}]""");
        var client = CreateClient(handler, "test-key", isEnabled: false);
        var ct = TestContext.Current.CancellationToken;

        var byTicker = await client.MapByTickerAsync("TEST", "US", ct);
        var byIsin = await client.MapByIsinAsync("ZZ0000000010", ct);
        var byFigi = await client.MapByShareClassFigiAsync("BBG000TEST01", ct);

        Assert.Null(handler.LastRequestContent);
        Assert.Empty(byTicker);
        Assert.Empty(byIsin);
        Assert.Empty(byFigi);
    }

    [Fact]
    public async Task MapByTickerAsync_WithValidTickerAndExchange_ReturnsListings()
    {
        // Arrange — a realistic OpenFIGI v3 mapping payload: matches live inside each job's "data"
        // array, use camelCase FIGI fields, and carry no currency field at all.
        var httpHandler = new MockHttpMessageHandler(response: """
            [
              {
                "data": [
                  {
                    "figi": "BBG000B9XRY4",
                    "name": "Apple Inc",
                    "ticker": "AAPL",
                    "exchCode": "US",
                    "compositeFIGI": "BBG000HKWL63",
                    "shareClassFIGI": "BBG001S5N8V8",
                    "securityType": "Common Stock",
                    "securityType2": "Common Stock",
                    "marketSector": "Equity",
                    "securityDescription": "AAPL"
                  }
                ]
              }
            ]
            """);

        var client = CreateClient(httpHandler);

        // Act
        var result = await client.MapByTickerAsync("AAPL", "US", TestContext.Current.CancellationToken);

        // Assert — no ISIN on the ticker path; FIGIs and security metadata are projected.
        Assert.Single(result);
        Assert.Null(result[0].Isin);
        Assert.Equal("BBG000B9XRY4", result[0].Figi);
        Assert.Equal("BBG000HKWL63", result[0].CompositeFigi);
        Assert.Equal("BBG001S5N8V8", result[0].ShareClassFigi);
        Assert.Equal("AAPL", result[0].Ticker);
        Assert.Equal("Apple Inc", result[0].Name);
        Assert.Equal("US", result[0].ExchCode);
        Assert.Equal("Common Stock", result[0].SecurityType);
        Assert.Equal("Common Stock", result[0].SecurityType2);
        Assert.Equal("Equity", result[0].MarketSector);
    }

    [Fact]
    public async Task MapByIsinAsync_WithValidIsin_ReturnsAllVenues()
    {
        // Arrange — a single job whose "data" array lists every venue for the ISIN. OpenFIGI does not
        // echo the ISIN; the client stamps the queried value back onto each result as a cross-reference.
        var httpHandler = new MockHttpMessageHandler(response: """
            [
              {
                "data": [
                  {
                    "figi": "BBG00B3T3HD3",
                    "shareClassFIGI": "BBG001S5W9D1",
                    "ticker": "CSPX",
                    "name": "iShares Core S&P 500 ETF",
                    "exchCode": "LN",
                    "securityType": "ETP",
                    "securityType2": "Mutual Fund",
                    "marketSector": "Equity"
                  },
                  {
                    "figi": "BBG00B3T3HF1",
                    "shareClassFIGI": "BBG001S5W9D1",
                    "ticker": "CSPX",
                    "name": "iShares Core S&P 500 ETF",
                    "exchCode": "SX",
                    "securityType": "ETP",
                    "securityType2": "Mutual Fund",
                    "marketSector": "Equity"
                  }
                ]
              }
            ]
            """);

        var client = CreateClient(httpHandler);

        // Act
        var result = await client.MapByIsinAsync("IE00B5BMR087", TestContext.Current.CancellationToken);

        // Assert — the queried ISIN is stamped onto every venue, and shareClassFigi is carried through.
        Assert.Equal(2, result.Count);
        Assert.All(result, x => Assert.Equal("IE00B5BMR087", x.Isin));
        Assert.All(result, x => Assert.Equal("BBG001S5W9D1", x.ShareClassFigi));
        Assert.Contains(result, x => x.ExchCode == "LN");
        Assert.Contains(result, x => x.ExchCode == "SX");
    }

    [Fact]
    public async Task MapByShareClassFigiAsync_WithValidFigi_MapsAndPreservesResponseIdentity()
    {
        var httpHandler = new MockHttpMessageHandler(response: """
            [{"data":[{"figi":"BBG000B9XRY4","ticker":"AAPL","name":"Apple Inc","exchCode":"US","compositeFIGI":"BBG000HKWL63","shareClassFIGI":"BBG001S5N8V8","securityType":"Common Stock","securityType2":"Common Stock","marketSector":"Equity"}]}]
            """);
        var client = CreateClient(httpHandler);

        var result = await client.MapByShareClassFigiAsync("BBG001S5N8V8", TestContext.Current.CancellationToken);

        using var request = JsonDocument.Parse(httpHandler.LastRequestContent!);
        var requestJob = request.RootElement[0];
        Assert.Equal("ID_BB_GLOBAL_SHARE_CLASS_LEVEL", requestJob.GetProperty("idType").GetString());
        Assert.Equal("BBG001S5N8V8", requestJob.GetProperty("idValue").GetString());
        Assert.False(requestJob.TryGetProperty("exchCode", out _));
        Assert.Null(result.Single().Isin);
        Assert.Equal("BBG000B9XRY4", result[0].Figi);
        Assert.Equal("BBG000HKWL63", result[0].CompositeFigi);
        Assert.Equal("BBG001S5N8V8", result[0].ShareClassFigi);
        Assert.Equal("AAPL", result[0].Ticker);
        Assert.Equal("Apple Inc", result[0].Name);
        Assert.Equal("US", result[0].ExchCode);
        Assert.Equal("Common Stock", result[0].SecurityType);
        Assert.Equal("Common Stock", result[0].SecurityType2);
        Assert.Equal("Equity", result[0].MarketSector);
    }

    [Fact]
    public async Task MapByShareClassFigiAsync_WithBlankFigi_ReturnsEmptyWithoutRequest()
    {
        var httpHandler = new MockHttpMessageHandler(response: "[]");
        var client = CreateClient(httpHandler);

        var result = await client.MapByShareClassFigiAsync(" ", TestContext.Current.CancellationToken);

        Assert.Empty(result);
        Assert.Null(httpHandler.LastRequestContent);
    }

    // OpenFIGI answers an empty exchCode with "exchCode must be a valid string" and no data.
    [Fact]
    public async Task MapByIsinAsync_OmitsExchCodeFromRequest()
    {
        var httpHandler = new MockHttpMessageHandler(response: "[]");
        var client = CreateClient(httpHandler);

        await client.MapByIsinAsync("IE00BK5BQT80", TestContext.Current.CancellationToken);

        using var request = JsonDocument.Parse(httpHandler.LastRequestContent!);
        Assert.False(request.RootElement[0].TryGetProperty("exchCode", out _));
    }

    [Fact]
    public async Task MapByTickerAsync_WithoutExchange_OmitsExchCodeFromRequest()
    {
        var httpHandler = new MockHttpMessageHandler(response: "[]");
        var client = CreateClient(httpHandler);

        await client.MapByTickerAsync("VWCE", null, TestContext.Current.CancellationToken);

        using var request = JsonDocument.Parse(httpHandler.LastRequestContent!);
        Assert.False(request.RootElement[0].TryGetProperty("exchCode", out _));
    }

    [Fact]
    public async Task MapByTickerAsync_WithEmptyTicker_ReturnsEmpty()
    {
        // Arrange
        var httpHandler = new MockHttpMessageHandler(response: "[]");
        var client = CreateClient(httpHandler);

        // Act
        var result = await client.MapByTickerAsync(string.Empty, ct: TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public async Task MapByTickerAsync_WhenApiReturnsFailure_Throws()
    {
        // Arrange — transport failures must surface so callers can enter cooldown.
        var httpHandler = new MockHttpMessageHandler(
            statusCode: HttpStatusCode.TooManyRequests,
            response: "Rate limited");

        var client = CreateClient(httpHandler);

        // Act / Assert
        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.MapByTickerAsync("AAPL", "US", TestContext.Current.CancellationToken));
    }

    private sealed class StubExternalServiceConfigService(ExternalServiceConfiguration config) : IExternalServiceConfigService
    {
        public ValueTask<ExternalServiceConfiguration> GetServiceAsync(string serviceName, CancellationToken ct = default) =>
            ValueTask.FromResult(config);

        public Task SaveServiceAsync(ExternalServiceConfiguration cfg, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private readonly string _response;

        public bool LastRequestHadApiKey { get; private set; }
        public string? LastRequestContent { get; private set; }

        public MockHttpMessageHandler(HttpStatusCode statusCode = HttpStatusCode.OK, string response = "")
        {
            _statusCode = statusCode;
            _response = response;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content?.Headers.Contains("X-OPENFIGI-APIKEY") ?? false)
                LastRequestHadApiKey = true;

            LastRequestContent = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();

            return Task.FromResult(new HttpResponseMessage
            {
                StatusCode = _statusCode,
                Content = new StringContent(_response)
            });
        }
    }
}
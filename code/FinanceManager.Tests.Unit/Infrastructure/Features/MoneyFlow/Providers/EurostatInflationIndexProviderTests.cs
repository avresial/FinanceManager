using FinanceManager.Infrastructure.Features.MoneyFlow.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using System.Globalization;
using System.Net;
using System.Text;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.MoneyFlow.Providers;

[Trait("Category", "Unit")]
public class EurostatInflationIndexProviderTests
{
    [Fact]
    public async Task GetIndexSeries_DatesEachLevelOnTheFirstOfItsMonth_AndRequestsTheMonthsAroundTheRange()
    {
        const string json = """
            {
              "value": { "0": 100.0, "1": 102.5 },
              "dimension": {
                "time": {
                  "category": {
                    "index": { "2026-01": 0, "2026-02": 1 }
                  }
                }
              }
            }
            """;
        var handler = new StubHandler(json);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://example.test/")
        };
        var provider = new EurostatInflationIndexProvider(
            httpClient,
            NullLogger<EurostatInflationIndexProvider>.Instance);
        var start = new DateTime(2026, 1, 15);
        var end = new DateTime(2026, 2, 20);

        var series = await provider.GetIndexSeriesAsync(
            start,
            end,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, series.Count);
        Assert.Equal(100m, series[new DateTime(2026, 1, 1)]);
        Assert.Equal(102.5m, series[new DateTime(2026, 2, 1)]);
        Assert.Contains("sinceTimePeriod=2024-10&untilTimePeriod=2026-03", handler.RequestUri?.Query);
    }

    [Theory]
    [InlineData("0001-02-01", "2026-02-20", "sinceTimePeriod=0001-01&untilTimePeriod=2026-03")]
    [InlineData("2026-01-15", "9999-12-15", "sinceTimePeriod=2024-10&untilTimePeriod=9999-12")]
    public async Task GetIndexSeries_NearTheCalendarLimits_KeepsTheRequestedMonthsRepresentable(string start, string end, string expectedPeriod)
    {
        var handler = new StubHandler("{}");
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://example.test/")
        };
        var provider = new EurostatInflationIndexProvider(
            httpClient,
            NullLogger<EurostatInflationIndexProvider>.Instance);

        var series = await provider.GetIndexSeriesAsync(
            DateTime.Parse(start, CultureInfo.InvariantCulture),
            DateTime.Parse(end, CultureInfo.InvariantCulture),
            TestContext.Current.CancellationToken);

        Assert.Empty(series);
        Assert.Contains(expectedPeriod, handler.RequestUri?.Query);
    }

    private sealed class StubHandler(string json) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
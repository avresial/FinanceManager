using FinanceManager.Infrastructure.Features.MoneyFlow.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using System.Globalization;
using System.Net;
using System.Text;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.MoneyFlow.Providers;

[Trait("Category", "Unit")]
public class EurostatInflationIndexProviderTests
{
    private const string _published = """
        {
          "value": { "0": 98.0, "1": 99.0, "2": 100.0, "3": 102.5, "4": 103.0, "5": 104.0 },
          "dimension": {
            "time": {
              "category": {
                "index": { "2024-09": 0, "2024-10": 1, "2026-01": 2, "2026-02": 3, "2026-03": 4, "2026-04": 5 }
              }
            }
          }
        }
        """;

    private readonly Clock _clock = new();
    private readonly EurostatInflationIndexCache _cache;
    private readonly StubHandler _handler = new();

    public EurostatInflationIndexProviderTests() => _cache = new(_clock);

    [Fact]
    public async Task GetIndexSeries_DownloadsTheWholeSeries_AndReturnsTheMonthsAroundTheRange()
    {
        var series = await GetAsync(new DateTime(2026, 1, 15), new DateTime(2026, 2, 20));

        Assert.DoesNotContain("TimePeriod", _handler.RequestUri?.Query);
        Assert.Equal(
            [new DateTime(2024, 10, 1), new DateTime(2026, 1, 1), new DateTime(2026, 2, 1), new DateTime(2026, 3, 1)],
            series.Keys.Order());
        Assert.Equal(102.5m, series[new DateTime(2026, 2, 1)]);
    }

    [Theory]
    [InlineData("0001-02-01", "2026-02-20", 5)]
    [InlineData("2026-01-15", "9999-12-15", 5)]
    public async Task GetIndexSeries_NearTheCalendarLimits_KeepsTheRequestedMonthsRepresentable(string start, string end, int months)
    {
        var series = await GetAsync(DateTime.Parse(start, CultureInfo.InvariantCulture), DateTime.Parse(end, CultureInfo.InvariantCulture));

        Assert.Equal(months, series.Count);
    }

    [Fact]
    public async Task GetIndexSeries_AnotherRange_UsesTheDownloadedSeriesUntilItExpires()
    {
        await GetAsync(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));
        _clock.Now += TimeSpan.FromHours(5);
        var later = await GetAsync(new DateTime(2026, 3, 1), new DateTime(2026, 4, 1));

        Assert.Equal(1, _handler.Requests);
        Assert.Equal(104m, later[new DateTime(2026, 4, 1)]);

        _clock.Now += TimeSpan.FromHours(19);
        await GetAsync(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));

        Assert.Equal(2, _handler.Requests);
    }

    [Fact]
    public async Task GetIndexSeries_AfterAFailure_AnswersEmptyWithoutAskingAgain_ThenRecoversWithinAMinute()
    {
        _handler.Status = HttpStatusCode.ServiceUnavailable;
        Assert.Empty(await GetAsync(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1)));
        _handler.Status = HttpStatusCode.OK;
        Assert.Empty(await GetAsync(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1)));
        Assert.Equal(1, _handler.Requests);

        _clock.Now += TimeSpan.FromMinutes(1);

        Assert.NotEmpty(await GetAsync(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1)));
        Assert.Equal(2, _handler.Requests);
    }

    [Fact]
    public async Task GetIndexSeries_ConcurrentCallers_ShareOneDownload_WhichACancelledCallerDoesNotStop()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Answer = answer.Task;
        using var leaving = new CancellationTokenSource();
        var start = new DateTime(2026, 1, 1);
        var end = new DateTime(2026, 2, 1);

        var first = CreateProvider().GetIndexSeriesAsync(start, end, leaving.Token);
        var second = GetAsync(start, end);
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        answer.SetResult();

        Assert.NotEmpty(await second);
        Assert.Equal(1, _handler.Requests);
        Assert.False(_handler.Token.IsCancellationRequested);
    }

    private Task<IReadOnlyDictionary<DateTime, decimal>> GetAsync(DateTime start, DateTime end) =>
        CreateProvider().GetIndexSeriesAsync(start, end, TestContext.Current.CancellationToken);

    // A new instance for every call, as the typed client gives every request.
    private EurostatInflationIndexProvider CreateProvider() => new(
        new HttpClient(_handler) { BaseAddress = new Uri("https://example.test/") },
        _cache,
        NullLogger<EurostatInflationIndexProvider>.Instance);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public int Requests { get; private set; }
        public CancellationToken Token { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public Task Answer { get; set; } = Task.CompletedTask;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Requests++;
            Token = cancellationToken;
            await Answer.WaitAsync(cancellationToken);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(_published, Encoding.UTF8, "application/json")
            };
        }
    }
}
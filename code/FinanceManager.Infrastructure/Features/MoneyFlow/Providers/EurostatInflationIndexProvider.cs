using FinanceManager.Domain.MoneyFlow.Services;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FinanceManager.Infrastructure.Features.MoneyFlow.Providers;

public class EurostatInflationIndexProvider(
    HttpClient httpClient,
    EurostatInflationIndexCache cache,
    ILogger<EurostatInflationIndexProvider> logger) : IInflationIndexProvider
{
    // A year of levels before the last published month, which can lie up to three months before the range:
    // a month is published in the middle of the next one, and January only at the end of February.
    private const int _historyMonths = 15;

    public async Task<IReadOnlyDictionary<DateTime, decimal>> GetIndexSeriesAsync(
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default)
    {
        if (start == default || end == default || end < start)
            return new Dictionary<DateTime, decimal>();

        // The month after the range closes the interpolation of the range's last month. Dates come from the
        // caller, so the wider period must stay inside the calendar.
        var since = start < DateTime.MinValue.AddMonths(_historyMonths) ? DateTime.MinValue : start.AddMonths(-_historyMonths);
        var until = end > DateTime.MaxValue.AddMonths(-1) ? DateTime.MaxValue : end.AddMonths(1);
        var firstMonth = new DateTime(since.Year, since.Month, 1);

        var published = await cache.GetAsync(DownloadSeriesAsync, cancellationToken);
        return published.Where(x => x.Key >= firstMonth && x.Key <= until).ToDictionary();
    }

    // The whole series is small (one figure a month), so one download serves every range.
    private async Task<IReadOnlyDictionary<DateTime, decimal>> DownloadSeriesAsync()
    {
        const string path = "prc_hicp_minr?freq=M&unit=I25&coicop18=TOTAL&geo=PL";

        try
        {
            var response = await httpClient.GetFromJsonAsync<EurostatResponse>(path);
            if (response?.Value is null || response.Dimension?.Time?.Category?.Index is null)
                return new Dictionary<DateTime, decimal>();

            var result = new SortedDictionary<DateTime, decimal>();
            foreach (var (period, position) in response.Dimension.Time.Category.Index)
            {
                if (!response.Value.TryGetValue(position.ToString(CultureInfo.InvariantCulture), out var value)
                    || !DateTime.TryParseExact(period, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    || value <= 0)
                    continue;

                result[date.Date] = value;
            }

            return result;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogWarning(ex, "Eurostat did not answer in time with the Polish inflation index");
            return new Dictionary<DateTime, decimal>();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Eurostat did not return the Polish inflation index");
            return new Dictionary<DateTime, decimal>();
        }
    }

    private sealed class EurostatResponse
    {
        [JsonPropertyName("value")]
        public Dictionary<string, decimal>? Value { get; set; }

        [JsonPropertyName("dimension")]
        public EurostatDimension? Dimension { get; set; }
    }

    private sealed class EurostatDimension
    {
        [JsonPropertyName("time")]
        public EurostatTime? Time { get; set; }
    }

    private sealed class EurostatTime
    {
        [JsonPropertyName("category")]
        public EurostatCategory? Category { get; set; }
    }

    private sealed class EurostatCategory
    {
        [JsonPropertyName("index")]
        public Dictionary<string, int>? Index { get; set; }
    }
}
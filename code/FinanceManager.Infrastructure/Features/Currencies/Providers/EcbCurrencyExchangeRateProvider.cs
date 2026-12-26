using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Net;

namespace FinanceManager.Infrastructure.Features.Currencies.Providers;

/// <summary>
/// Resolves official EUR reference rates from the public, keyless ECB (European Central Bank) Data Portal
/// EXR dataset. Each series (<c>D.{CURRENCY}.EUR.SP00.A</c>) quotes the observation as units of the
/// foreign currency per one EUR, so this provider serves EUR pairs in both directions and computes cross
/// rates for two non-EUR currencies that are both quoted against EUR (<c>rate(A→B) = obs(B)/obs(A)</c>).
/// Unsupported currencies and non-publication days come back from ECB as HTTP 404 and are reported as
/// <see cref="CurrencyExchangeRateProviderStatus.NotFound"/> rather than a failure.
/// </summary>
internal sealed class EcbCurrencyExchangeRateProvider(
    HttpClient httpClient,
    IOptions<EcbOptions> options,
    ILogger<EcbCurrencyExchangeRateProvider> logger) : ICurrencyExchangeRateProvider
{
    private const string _eur = "EUR";

    // ECB reference rates come out on working days only.
    public string MissCacheSettings { get; } = RateProviderAddress.CacheSettings(options.Value.Enabled, options.Value.BaseUrl);

    public bool BlocksMissConfirmation(Currency from, Currency to) =>
        MissCacheSettings.Length == 0;

    public bool NeverPublishesOn(DateTime date) => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    public Task<CurrencyExchangeRateProviderResult> GetExchangeRateAsync(
        Currency fromCurrency,
        Currency toCurrency,
        DateTime date) =>
        GetExchangeRateCoreAsync(fromCurrency, toCurrency, date, CancellationToken.None);

    Task<CurrencyExchangeRateProviderResult> ICurrencyExchangeRateProvider.GetExchangeRateAsync(
        Currency fromCurrency,
        Currency toCurrency,
        DateTime date,
        CancellationToken cancellationToken) =>
        GetExchangeRateCoreAsync(fromCurrency, toCurrency, date, cancellationToken);

    private async Task<CurrencyExchangeRateProviderResult> GetExchangeRateCoreAsync(
        Currency fromCurrency,
        Currency toCurrency,
        DateTime date,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!options.Value.Enabled)
            return new(CurrencyExchangeRateProviderStatus.NotFound);

        // Any identical pair is 1:1 — short-circuit before the cross-rate branch would issue two
        // redundant HTTP calls for the same series.
        if (IsSameCurrency(fromCurrency, toCurrency))
            return new(CurrencyExchangeRateProviderStatus.Success, 1m);

        var fromEur = IsEur(fromCurrency);
        var toEur = IsEur(toCurrency);

        if (fromEur)
        {
            // EUR → CODE: the observation is already CODE per EUR.
            var (failed, obs) = await GetObservationAsync(Normalize(toCurrency), date, cancellationToken);
            if (failed) return new(CurrencyExchangeRateProviderStatus.Failed);
            return obs is decimal codePerEur && codePerEur > 0
                ? new(CurrencyExchangeRateProviderStatus.Success, codePerEur)
                : new(CurrencyExchangeRateProviderStatus.NotFound);
        }

        if (toEur)
        {
            // CODE → EUR: invert CODE per EUR.
            var (failed, obs) = await GetObservationAsync(Normalize(fromCurrency), date, cancellationToken);
            if (failed) return new(CurrencyExchangeRateProviderStatus.Failed);
            return obs is decimal codePerEur && codePerEur > 0
                ? new(CurrencyExchangeRateProviderStatus.Success, 1m / codePerEur)
                : new(CurrencyExchangeRateProviderStatus.NotFound);
        }

        // Cross rate A → B via EUR: (B per EUR) / (A per EUR).
        var (fromFailed, fromObs) = await GetObservationAsync(Normalize(fromCurrency), date, cancellationToken);
        if (fromFailed) return new(CurrencyExchangeRateProviderStatus.Failed);
        if (fromObs is not decimal aPerEur || aPerEur <= 0)
            return new(CurrencyExchangeRateProviderStatus.NotFound);

        var (toFailed, toObs) = await GetObservationAsync(Normalize(toCurrency), date, cancellationToken);
        if (toFailed) return new(CurrencyExchangeRateProviderStatus.Failed);
        if (toObs is not decimal bPerEur || bPerEur <= 0)
            return new(CurrencyExchangeRateProviderStatus.NotFound);

        return new(CurrencyExchangeRateProviderStatus.Success, bPerEur / aPerEur);
    }

    public Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> GetExchangeRateAsync(
        Currency fromCurrency,
        Currency toCurrency,
        DateTime dateStart,
        DateTime dateEnd) =>
        GetExchangeRateRangeCoreAsync(fromCurrency, toCurrency, dateStart, dateEnd, CancellationToken.None);

    Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> ICurrencyExchangeRateProvider.GetExchangeRateAsync(
        Currency fromCurrency,
        Currency toCurrency,
        DateTime dateStart,
        DateTime dateEnd,
        CancellationToken cancellationToken) =>
        GetExchangeRateRangeCoreAsync(fromCurrency, toCurrency, dateStart, dateEnd, cancellationToken);

    private async Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> GetExchangeRateRangeCoreAsync(
        Currency fromCurrency,
        Currency toCurrency,
        DateTime dateStart,
        DateTime dateEnd,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var start = dateStart.Date;
        var end = dateEnd.Date;
        if (start > end) (start, end) = (end, start);
        if ((end - start).Days < 0) return [];

        if (!options.Value.Enabled)
            return AllDates(start, end, new(CurrencyExchangeRateProviderStatus.NotFound));

        if (IsSameCurrency(fromCurrency, toCurrency))
            return AllDates(start, end, new(CurrencyExchangeRateProviderStatus.Success, 1m));

        var fromEur = IsEur(fromCurrency);
        var toEur = IsEur(toCurrency);

        if (fromEur || toEur)
        {
            var code = Normalize(fromEur ? toCurrency : fromCurrency);
            var (failed, series) = await GetSeriesAsync(code, start, end, cancellationToken);
            if (failed)
                return AllDates(start, end, new(CurrencyExchangeRateProviderStatus.Failed));

            return EnumerateDates(start, end).Select(d =>
            {
                if (series.TryGetValue(d, out var codePerEur) && codePerEur > 0)
                    return (d, new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.Success, fromEur ? codePerEur : 1m / codePerEur));
                return (d, new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.NotFound));
            }).ToList();
        }

        // The two legs are independent, so fetch them concurrently.
        var fromTask = GetSeriesAsync(Normalize(fromCurrency), start, end, cancellationToken);
        var toTask = GetSeriesAsync(Normalize(toCurrency), start, end, cancellationToken);
        await Task.WhenAll(fromTask, toTask);
        var (fromFailed, fromSeries) = await fromTask;
        var (toFailed, toSeries) = await toTask;
        if (fromFailed || toFailed)
            return AllDates(start, end, new(CurrencyExchangeRateProviderStatus.Failed));

        return EnumerateDates(start, end).Select(d =>
        {
            if (fromSeries.TryGetValue(d, out var aPerEur) && aPerEur > 0 &&
                toSeries.TryGetValue(d, out var bPerEur) && bPerEur > 0)
                return (d, new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.Success, bPerEur / aPerEur));
            return (d, new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.NotFound));
        }).ToList();
    }

    private static List<(DateTime Date, CurrencyExchangeRateProviderResult Result)> AllDates(DateTime start, DateTime end, CurrencyExchangeRateProviderResult result) =>
        EnumerateDates(start, end).Select(d => (d, result)).ToList();

    private async Task<(bool Failed, decimal? Value)> GetObservationAsync(
        string code,
        DateTime date,
        CancellationToken cancellationToken)
    {
        var (failed, series) = await GetSeriesAsync(code, date, date, cancellationToken);
        if (failed) return (true, null);
        return series.TryGetValue(date.Date, out var value) ? (false, value) : (false, null);
    }

    // Returns (Failed, date→(code per EUR)). ECB answers a range with no observations with an empty CSV body and an
    // unknown series with a 404 naming it; both yield an empty map. Any other answer is a failure, because an empty
    // map is remembered as "no rate on these days".
    private async Task<(bool Failed, Dictionary<DateTime, decimal> Series)> GetSeriesAsync(
        string code,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken)
    {
        var baseUrl = options.Value.BaseUrl.TrimEnd('/');
        var url = $"{baseUrl}/data/EXR/D.{code}.EUR.SP00.A?startPeriod={Iso(start)}&endPeriod={Iso(end)}&format=csvdata";

        try
        {
            using var response = await httpClient.GetAsync(url, cancellationToken);
            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound && responseContent.Contains("No Series was returned", StringComparison.Ordinal))
                return (false, []);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("ECB returned {StatusCode} for {Code} {Start:yyyy-MM-dd}..{End:yyyy-MM-dd}.", response.StatusCode, code, start, end);
                return (true, []);
            }

            if (response.Content.Headers.ContentType?.MediaType == "text/csv" && ParseCsv(responseContent) is { } series)
                return (false, series);

            logger.LogWarning("ECB returned an unrecognised answer for {Code} {Start:yyyy-MM-dd}..{End:yyyy-MM-dd}.", code, start, end);
            return (true, []);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "ECB request cancelled or timed out for {Code} {Start:yyyy-MM-dd}..{End:yyyy-MM-dd}.", code, start, end);
            return (true, []);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "ECB request failed for {Code} {Start:yyyy-MM-dd}..{End:yyyy-MM-dd}.", code, start, end);
            return (true, []);
        }
    }

    // ECB csvdata is a header row followed by one observation per line; TIME_PERIOD and OBS_VALUE column
    // positions are resolved from the header so the parser tolerates column-order changes. A holiday row has an
    // empty OBS_VALUE. Returns null when the content is not such a CSV.
    private static Dictionary<DateTime, decimal>? ParseCsv(string content)
    {
        Dictionary<DateTime, decimal> series = [];
        var lines = content.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        if (lines.Length == 0) return series;

        var header = SplitCsvLine(lines[0]);
        var timeIndex = Array.FindIndex(header, h => h.Equals("TIME_PERIOD", StringComparison.OrdinalIgnoreCase));
        var valueIndex = Array.FindIndex(header, h => h.Equals("OBS_VALUE", StringComparison.OrdinalIgnoreCase));
        if (timeIndex < 0 || valueIndex < 0) return null;

        foreach (var line in lines.Skip(1))
        {
            var fields = SplitCsvLine(line);
            if (fields.Length <= timeIndex || fields.Length <= valueIndex) return null;
            if (!DateTime.TryParseExact(fields[timeIndex], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return null;
            if (fields[valueIndex].Length == 0) continue;
            if (!decimal.TryParse(fields[valueIndex], NumberStyles.Any, CultureInfo.InvariantCulture, out var value) || value <= 0)
                return null;
            series[day.Date] = value;
        }

        return series;
    }

    private static string[] SplitCsvLine(string line) =>
        line.TrimEnd('\r').Split(',').Select(f => f.Trim().Trim('"')).ToArray();

    private static IEnumerable<DateTime> EnumerateDates(DateTime start, DateTime end)
    {
        for (var day = start; day <= end; day = day.AddDays(1))
            yield return day;
    }

    private static bool IsEur(Currency currency) => string.Equals(currency.ShortName, _eur, StringComparison.OrdinalIgnoreCase);

    private static bool IsSameCurrency(Currency from, Currency to) =>
        string.Equals(from.ShortName, to.ShortName, StringComparison.OrdinalIgnoreCase);

    // yyyy-MM-dd is numeric; force invariant culture so non-Latin digit cultures still emit ASCII dates.
    private static string Iso(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Normalize(Currency currency) => currency.ShortName.Trim().ToUpperInvariant();
}
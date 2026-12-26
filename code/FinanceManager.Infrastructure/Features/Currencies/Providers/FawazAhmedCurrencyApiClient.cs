using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;

namespace FinanceManager.Infrastructure.Features.Currencies.Providers;

internal sealed class FawazAhmedCurrencyApiClient(
    HttpClient httpClient,
    ILogger<FawazAhmedCurrencyApiClient> logger,
    IDateTimeProvider dateTimeProvider) : ICurrencyExchangeRateProvider
{
    // The npm-backed API has no date-versioned releases before its migration on 2024-03-02.
    private static readonly DateOnly _firstAvailableDate = new(2024, 3, 2);

    public bool RequestsEachDaySeparately => true;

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

        if (DateOnly.FromDateTime(date) < _firstAvailableDate)
            return new(CurrencyExchangeRateProviderStatus.OutOfRange);

        try
        {
            using var response = await httpClient.GetAsync(
                $"https://cdn.jsdelivr.net/npm/@fawazahmed0/currency-api@{date:yyyy-MM-dd}/v1/currencies/{fromCurrency.ShortName.ToLowerInvariant()}.json",
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NotFound && DateOnly.FromDateTime(date) == DateOnly.FromDateTime(dateTimeProvider.UtcNow))
                {
                    var retryAtUtc = DateTime.SpecifyKind(date.Date.AddDays(1), DateTimeKind.Utc);
                    logger.LogInformation(
                        "Currency API has not published the exchange rate for {FromCurrency} to {ToCurrency} on {Date:yyyy-MM-dd}; it is safe to retry after {RetryAtUtc:O}.",
                        fromCurrency,
                        toCurrency,
                        date,
                        retryAtUtc);
                    return new(CurrencyExchangeRateProviderStatus.NotYetPublished, RetryAtUtc: retryAtUtc);
                }

                var errorMessage = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogWarning("Currency API returned {StatusCode} for {FromCurrency} to {ToCurrency} on {Date}: {Message}", response.StatusCode, fromCurrency, toCurrency, date, errorMessage.Trim());
                // jsDelivr's own texts for a date or a currency it does not have; any other 404 is not an answer.
                var noSuchRate = response.StatusCode == HttpStatusCode.NotFound &&
                    (errorMessage.StartsWith("Couldn't find the requested release version", StringComparison.Ordinal) ||
                     errorMessage.StartsWith("Couldn't find the requested file", StringComparison.Ordinal));
                return new(noSuchRate
                    ? CurrencyExchangeRateProviderStatus.NotFound
                    : CurrencyExchangeRateProviderStatus.Failed);
            }

            await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(contentStream, cancellationToken: cancellationToken);

            if (!document.RootElement.TryGetProperty(fromCurrency.ShortName.ToLowerInvariant(), out var fromCurrencyRates))
            {
                logger.LogWarning("Currency API returned no rates for {FromCurrency} on {Date}.", fromCurrency, date);
                return new(CurrencyExchangeRateProviderStatus.Failed);
            }

            if (!fromCurrencyRates.TryGetProperty(toCurrency.ShortName.ToLowerInvariant(), out var exchangeRate))
                return new(CurrencyExchangeRateProviderStatus.NotFound);

            return exchangeRate.TryGetDecimal(out var value)
                ? new(CurrencyExchangeRateProviderStatus.Success, value)
                : new(CurrencyExchangeRateProviderStatus.Failed);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Currency API returned invalid JSON for {FromCurrency} to {ToCurrency} on {Date}", fromCurrency, toCurrency, date);
            return new(CurrencyExchangeRateProviderStatus.Failed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Fawaz request cancelled or timed out for {FromCurrency} to {ToCurrency} on {Date}.", fromCurrency, toCurrency, date);
            return new(CurrencyExchangeRateProviderStatus.Failed);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get exchange rate from {FromCurrency} to {ToCurrency} on {Date}", fromCurrency, toCurrency, date);
            return new(CurrencyExchangeRateProviderStatus.Failed);
        }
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
        var totalDays = (end - start).Days + 1;
        if (totalDays <= 0) return [];

        const int batchSize = 50;
        List<(DateTime Date, CurrencyExchangeRateProviderResult Result)> rates = [];

        for (var offset = 0; offset < totalDays; offset += batchSize)
        {
            var currentBatchSize = Math.Min(batchSize, totalDays - offset);
            List<DateTime> batchDates = [];
            List<Task<CurrencyExchangeRateProviderResult>> batchTasks = [];

            for (var i = 0; i < currentBatchSize; i++)
            {
                var date = start.AddDays(offset + i);
                batchDates.Add(date);
                batchTasks.Add(DateOnly.FromDateTime(date) < _firstAvailableDate
                    ? Task.FromResult(new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.OutOfRange))
                    : GetExchangeRateCoreAsync(fromCurrency, toCurrency, date, cancellationToken));
            }

            var batchResults = await Task.WhenAll(batchTasks);
            for (var i = 0; i < batchResults.Length; i++)
                rates.Add((batchDates[i], batchResults[i]));
        }

        return rates;
    }
}
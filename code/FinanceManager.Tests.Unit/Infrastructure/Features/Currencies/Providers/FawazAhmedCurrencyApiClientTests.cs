using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Infrastructure.Features.Currencies.Providers;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Net;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Currencies.Providers;

[Collection("Infrastructure")]
[Trait("Category", "Unit")]
public class FawazAhmedCurrencyApiClientTests
{
    private static readonly Currency _usd = new(1, "USD", "$");
    private static readonly Currency _eur = new(2, "EUR", "€");
    private static readonly DateTime _date = new(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    private static FawazAhmedCurrencyApiClient CreateProvider() =>
        new(
            new HttpClient(new NeverCalledHandler()),
            NullLogger<FawazAhmedCurrencyApiClient>.Instance,
            new FakeDateTimeProvider(_date.AddDays(31)));

    [Fact]
    public async Task CancellablePoint_ThrowsWhenTokenIsAlreadyCancelled()
    {
        ICurrencyExchangeRateProvider provider = CreateProvider();

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetExchangeRateAsync(
            _usd,
            _eur,
            _date,
            new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task CancellableRange_ThrowsWhenTokenIsAlreadyCancelled()
    {
        ICurrencyExchangeRateProvider provider = CreateProvider();

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetExchangeRateAsync(
            _usd,
            _eur,
            _date,
            _date.AddDays(1),
            new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Couldn't find the requested release version 2024-04-01.", CurrencyExchangeRateProviderStatus.NotFound)]
    [InlineData(HttpStatusCode.NotFound, "Couldn't find the requested file /v1/currencies/usd.json in @fawazahmed0/currency-api.", CurrencyExchangeRateProviderStatus.NotFound)]
    [InlineData(HttpStatusCode.OK, """{"date":"2024-04-01","usd":{"eur":0.9}}""", CurrencyExchangeRateProviderStatus.NotFound)]
    [InlineData(HttpStatusCode.NotFound, "<html>Not found</html>", CurrencyExchangeRateProviderStatus.Failed)]
    [InlineData(HttpStatusCode.NotFound, "", CurrencyExchangeRateProviderStatus.Failed)]
    [InlineData(HttpStatusCode.OK, "{}", CurrencyExchangeRateProviderStatus.Failed)]
    [InlineData(HttpStatusCode.OK, """{"usd":null}""", CurrencyExchangeRateProviderStatus.Failed)]
    [InlineData(HttpStatusCode.OK, """{"usd":{"pln":"n/a"}}""", CurrencyExchangeRateProviderStatus.Failed)]
    [InlineData(HttpStatusCode.OK, "<html>Maintenance</html>", CurrencyExchangeRateProviderStatus.Failed)]
    public async Task OnlyARecognisedAnswerWithoutTheRateIsNotFound(HttpStatusCode status, string body, CurrencyExchangeRateProviderStatus expected)
    {
        var client = new FawazAhmedCurrencyApiClient(
            new HttpClient(new AnswerHandler(status, body)),
            NullLogger<FawazAhmedCurrencyApiClient>.Instance,
            Mock.Of<IDateTimeProvider>());

        var result = await client.GetExchangeRateAsync(new Currency(1, "USD", "$"), new Currency(0, "PLN", "zl"), new DateTime(2024, 4, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(expected, result.Status);
    }

    private sealed class AnswerHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    private sealed class NeverCalledHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The pre-cancelled request must not reach the HTTP handler.");
    }
}
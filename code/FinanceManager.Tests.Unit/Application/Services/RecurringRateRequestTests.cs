using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Infrastructure.Features.Currencies.Providers;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>Subscriptions converted through the real rate chain, down to the HTTP requests of a real provider.</summary>
[Trait("Category", "Unit")]
public sealed class RecurringRateRequestTests : IDisposable
{
    private const int _userId = 7;
    private const int _pln = 0;
    private const int _usd = 1;
    private const int _eur = 2;
    private static readonly DateTime _today = new(2026, 7, 29, 0, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly CountingHandler _handler = new();
    private readonly AppDbContext _context =
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    public void Dispose()
    {
        _context.Dispose();
        _cache.Dispose();
        _handler.Dispose();
    }

    [Fact]
    public async Task Requests_DependOnTheRangeAndNotOnTheNumberOfCharges_AndARepeatLoadSendsNone()
    {
        AddMonthly("Cloudbox", -10m, _usd, months: 12);
        var one = await GetAsync();
        var requestsForOne = _handler.Requests.Count;

        _cache.Compact(1);
        _context.ExchangeRates.RemoveRange(_context.ExchangeRates);
        await _context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _handler.Requests.Clear();
        foreach (var merchant in new[] { "Streambox", "Musicbox", "Gymbox" }) AddMonthly(merchant, -25m, _usd, months: 12);
        var four = await GetAsync();

        Assert.All(one.Concat(four), x => Assert.All(x.Charges, charge => Assert.Equal((x.Original!.LastAmount * 4m, "PLN"), (charge.Amount, charge.Currency))));
        Assert.Equal(48, four.Sum(x => x.Charges.Count));
        // About 240 working days, at most 60 to a request.
        Assert.InRange(requestsForOne, 1, 6);
        Assert.Equal(requestsForOne, _handler.Requests.Count);

        _handler.Requests.Clear();
        await GetAsync();
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task PaymentsOnlyInTheRequestedCurrency_SendNoRequest()
    {
        AddMonthly("Cloudbox", -10m, _pln, months: 12);

        Assert.Equal(("PLN", 10m), Assert.Single((await GetAsync()).Select(x => (x.Currency, x.LastAmount))));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task ACurrencyOnlyIncomeIsPaidIn_IsNotRequestedWhenIncomeIsLeftOut()
    {
        AddMonthly("Cloudbox", -10m, _usd, months: 3);
        AddMonthly("Salary", 900m, _eur, months: 3);

        var results = await GetAsync();

        Assert.Equal("Cloudbox", Assert.Single(results).Name);
        Assert.All(_handler.Requests, url => Assert.Contains("/usd/", url, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(new[] { "EUR", "PLN" }, null, 40)]
    [InlineData(new[] { "PLN", "EUR" }, null, 2.5)]
    [InlineData(new[] { "EUR", "USD" }, new[] { "USD", "PLN" }, 160)]
    public async Task WithoutAnyRateInTheRange_AnOlderStoredOneStillConverts(string[] pair, string[]? secondPair, decimal expected)
    {
        var old = _today.AddYears(-1);
        var repository = new ExchangeRateRepository(_context);
        await repository.Add(pair[0], pair[1], old, 4m, TestContext.Current.CancellationToken);
        if (secondPair is not null) await repository.Add(secondPair[0], secondPair[1], old, 4m, TestContext.Current.CancellationToken);
        AddMonthly("Cloudbox", -10m, _eur, months: 3);
        _handler.Status = HttpStatusCode.ServiceUnavailable;

        var result = Assert.Single(await GetAsync());

        Assert.Equal(("PLN", expected), (result.Currency, result.LastAmount));
        Assert.All(result.Charges, charge => Assert.Equal((expected, "PLN"), (charge.Amount, charge.Currency)));
    }

    private Task<List<RecurringTransactionResult>> GetAsync()
    {
        var subscriptions = new Mock<IRecurringSubscriptionRepository>();
        subscriptions.Setup(x => x.GetAll(_userId, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var repository = new ExchangeRateRepository(_context);
        ICurrencyExchangeRateProvider provider = new NbpCurrencyExchangeRateProvider(
            new HttpClient(_handler, disposeHandler: false),
            Options.Create(new NbpOptions { BaseUrl = "https://rates.test/api", Enabled = true }),
            NullLogger<NbpCurrencyExchangeRateProvider>.Instance);
        // The same chain as the application registers.
        var exchange = new CurrencyExchangeService(new CachedCurrencyExchangeRateSource(new StoredCurrencyExchangeRateSource(repository,
            new ConfirmedMissCurrencyExchangeRateSource(new CurrencyExchangeRateProviderSource([provider], new(_cache)), _cache, repository, new([provider]))), _cache));

        return new RecurringTransactionDetectorService(_ledger, subscriptions.Object, exchange, repository, new FakeDateTimeProvider(_today))
            .GetRecurringTransactions(_userId, DefaultCurrency.PLN, includeIncome: false, TestContext.Current.CancellationToken);
    }

    private void AddMonthly(string merchant, decimal amount, int currencyId, int months)
    {
        for (var month = months - 1; month >= 0; month--)
            _ledger.Add(currencyId, new DateTime(2026, 7, 15).AddMonths(-month), amount, [], merchant, merchant);
    }

    /// <summary>Answers a range with 4.0 for every working day in it, as NBP does.</summary>
    private sealed class CountingHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsolutePath);
            var parts = request.RequestUri.AbsolutePath.Trim('/').Split('/');
            var (start, end) = (DateTime.Parse(parts[^2]), DateTime.Parse(parts[^1]));
            var rates = Enumerable.Range(0, (end - start).Days + 1).Select(day => start.AddDays(day))
                .Where(day => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                .Select(day => $$"""{"effectiveDate":"{{day:yyyy-MM-dd}}","mid":4.0}""");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent($$"""{"rates":[{{string.Join(',', rates)}}]}""") });
        }
    }
}
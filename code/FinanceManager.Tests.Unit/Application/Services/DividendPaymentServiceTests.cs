using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Portfolio.Dividends;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public class DividendPaymentServiceTests
{
    private readonly Mock<IDividendPaymentRepository> _payments = new();
    private readonly Mock<ICurrencyRepository> _currencies = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new(MockBehavior.Strict);
    private readonly Mock<TimeProvider> _clock = new();
    private DividendPaymentService Service => new(_payments.Object, _currencies.Object, _users.Object,
        new MoneyFlowRateCache(_exchange.Object), _clock.Object, NullLogger<DividendPaymentService>.Instance);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstPage_UsesOnlyThisYearAndKnownPaymentDayRates(bool knownTarget)
    {
        var ct = TestContext.Current.CancellationToken;
        var first = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _clock.Setup(x => x.GetUtcNow()).Returns(first.AddDays(2));
        _payments.Setup(x => x.GetHistory(1, 1, 1, ct)).ReturnsAsync(new DividendPaymentPage([], 10, 1, 1));
        _payments.Setup(x => x.GetDailyTotals(1, new(2026, 1, 1), new(2026, 1, 3), ct)).ReturnsAsync(
        [
            new(new(2026, 1, 1), "USD", 20, 2),
            new(new(2026, 1, 2), "USD", 5, 1),
            new(new(2026, 1, 3), "USD", 10, 1),
            new(new(2026, 1, 3), "PLN", 9, 1),
            new(new(2026, 1, 3), "XYZ", 100, 1),
            new(new(2026, 1, 3), "EUR", 100, 1),
            new(new(2026, 1, 3), "CHF", 100, 1)
        ]);
        _users.Setup(x => x.GetUser(1)).ReturnsAsync(new User { Login = "owner", CreationDate = first, PreferredCurrencyId = 42 });
        if (knownTarget) _currencies.Setup(x => x.GetCurrency(42, ct)).ReturnsAsync(DefaultCurrency.PLN);
        _currencies.Setup(x => x.GetByCode("PLN", ct)).ReturnsAsync(DefaultCurrency.PLN);
        var franc = new Currency(3, "CHF", "CHF");
        _currencies.Setup(x => x.GetByCode("CHF", ct)).ReturnsAsync(franc);
        _exchange.Setup(x => x.GetExchangeRateAsync(franc, DefaultCurrency.PLN, first.AddDays(-7), first.AddDays(2), ct)).ReturnsAsync([]);
        var euro = new Currency(2, "EUR", "€");
        _currencies.Setup(x => x.GetByCode("EUR", ct)).ReturnsAsync(euro);
        _exchange.Setup(x => x.GetExchangeRateAsync(euro, DefaultCurrency.PLN, first.AddDays(-7), first.AddDays(2), ct)).ThrowsAsync(new HttpRequestException());
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, first.AddDays(-7), first.AddDays(2), ct))
            .ReturnsAsync([(first.AddDays(-2), 3m), (first.AddDays(1), 4m), (first.AddDays(2), 5m)]);

        var result = await Service.GetHistory(1, 1, 1, ct);

        Assert.Equal(knownTarget ? new DividendYearTotal(2026, 139, "PLN", 3) : new DividendYearTotal(2026, 0, null, 8), result.YearTotal);
        _exchange.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, first.AddDays(-7), first.AddDays(2), ct), knownTarget ? Times.Once() : Times.Never());
    }

    public DividendPaymentServiceTests()
    {
        _currencies.Setup(x => x.GetByCode("USD", It.IsAny<CancellationToken>())).ReturnsAsync(new Currency(1, "USD", "$"));
        _payments.Setup(x => x.HasHolding(1, 8, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _payments.Setup(x => x.Add(It.IsAny<DividendPayment>(), It.IsAny<CancellationToken>())).ReturnsAsync((DividendPayment p, CancellationToken _) => p);
    }
    private static DividendPaymentRequest Request() => new() { AssetListingId = 8, PaymentDate = new(2020, 1, 1), Amount = 12.34m, Currency = " usd ", Notes = " received " };

    [Fact]
    public async Task Save_NormalizesCashRecordWithoutTradeWrites()
    {
        await Service.Save(1, null, Request(), TestContext.Current.CancellationToken);
        _payments.Verify(x => x.Add(It.Is<DividendPayment>(p => p.UserId == 1 && p.AssetListingId == 8 && p.Amount == 12.34m && p.Currency == "USD" && p.Notes == "received" && p.CreatedAt != default), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ForgedRecordId_IsRejectedOnUpdateAndDelete()
    {
        _payments.Setup(x => x.Get(9, It.IsAny<CancellationToken>())).ReturnsAsync(new DividendPayment { Id = 9, UserId = 2 });
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service.Save(1, 9, Request(), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service.Delete(1, 9, TestContext.Current.CancellationToken));
        _payments.Verify(x => x.Save(It.IsAny<CancellationToken>()), Times.Never);
        _payments.Verify(x => x.Delete(It.IsAny<DividendPayment>(), It.IsAny<CancellationToken>()), Times.Never);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10000000000)]
    public async Task InvalidAmount_IsRejected(decimal amount)
    {
        var request = Request(); request.Amount = amount;
        await Assert.ThrowsAsync<ArgumentException>(() => Service.Save(1, null, request, TestContext.Current.CancellationToken));
        _payments.Verify(x => x.Add(It.IsAny<DividendPayment>(), It.IsAny<CancellationToken>()), Times.Never);
    }
    [Fact]
    public async Task FutureDateUnknownCurrencyAndUnownedHolding_AreRejected()
    {
        var request = Request(); request.PaymentDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);
        await Assert.ThrowsAsync<ArgumentException>(() => Service.Save(1, null, request, TestContext.Current.CancellationToken));
        request = Request(); request.Currency = "XYZ";
        await Assert.ThrowsAsync<ArgumentException>(() => Service.Save(1, null, request, TestContext.Current.CancellationToken));
        request = Request(); request.AssetListingId = 99;
        await Assert.ThrowsAsync<ArgumentException>(() => Service.Save(1, null, request, TestContext.Current.CancellationToken));
    }
    [Fact]
    public async Task ExistingRecordRemainsEditableAfterTradesRemoved()
    {
        var record = new DividendPayment { Id = 7, UserId = 1, AssetListingId = 8, Amount = 1 };
        _payments.Setup(x => x.Get(7, It.IsAny<CancellationToken>())).ReturnsAsync(record);
        _payments.Setup(x => x.HasHolding(1, 8, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        await Service.Save(1, 7, Request(), TestContext.Current.CancellationToken);
        Assert.Equal(12.34m, record.Amount);
        _payments.Verify(x => x.Save(It.IsAny<CancellationToken>()), Times.Once);
    }
    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 51)]
    [InlineData(2147483647, 20)]
    public async Task InvalidPaging_IsRejected(int page, int size) =>
        await Assert.ThrowsAsync<ArgumentException>(() => Service.GetHistory(1, page, size, TestContext.Current.CancellationToken));
}
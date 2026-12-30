using FinanceManager.Api.Features.MoneyFlow.Controllers;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using System.Security.Claims;
namespace FinanceManager.Tests.Unit.Api.Features.MoneyFlow.Controllers;

[Collection("Api")]
[Trait("Category", "Unit")]
public class MoneyFlowControllerTests
{
    private const int _testUserId = 1;

    private readonly Mock<INetWorthService> _mockNetWorthService;
    private readonly Mock<ILabelsValueService> _mockLabelsValueService;
    private readonly Mock<IInvestmentRateService> _mockInvestmentRateService;
    private readonly Mock<ISavingsRateService> _mockSavingsRateService;
    private readonly Mock<IBalanceService> _mockBalanceService;
    private readonly Mock<ICurrencyRepository> _mockCurrencyRepository;
    private readonly MoneyFlowController _controller;

    public MoneyFlowControllerTests()
    {
        _mockNetWorthService = new Mock<INetWorthService>();
        _mockLabelsValueService = new Mock<ILabelsValueService>();
        _mockInvestmentRateService = new Mock<IInvestmentRateService>();
        _mockSavingsRateService = new Mock<ISavingsRateService>();
        _mockBalanceService = new Mock<IBalanceService>();
        _mockCurrencyRepository = new Mock<ICurrencyRepository>();
        _mockCurrencyRepository.Setup(repo => repo.GetCurrencies(It.IsAny<CancellationToken>()))
            .Returns(new[] { DefaultCurrency.PLN, DefaultCurrency.USD }.ToAsyncEnumerable());
        _mockCurrencyRepository.Setup(repo => repo.GetCurrency(DefaultCurrency.PLN.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DefaultCurrency.PLN);
        _mockCurrencyRepository.Setup(repo => repo.GetCurrency(DefaultCurrency.USD.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DefaultCurrency.USD);
        _controller = new MoneyFlowController(_mockNetWorthService.Object, _mockLabelsValueService.Object,
            _mockInvestmentRateService.Object, _mockSavingsRateService.Object, _mockBalanceService.Object, _mockCurrencyRepository.Object);

        // Mock user identity
        var user = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, _testUserId.ToString())], "mock"));

        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = user }
        };
    }

    [Fact]
    public async Task GetSavingsRate_ReturnsRatesForAuthenticatedUser_AndForwardsCancellationToken()
    {
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        var expected = new SavingsRate { Start = start, End = end, Salary = 1000m, Spending = 700m };
        var ct = TestContext.Current.CancellationToken;
        _mockSavingsRateService.Setup(x => x.GetSavingsRate(_testUserId, DefaultCurrency.PLN, start, end, ct))
            .Returns(new[] { expected }.ToAsyncEnumerable());

        var result = await _controller.GetSavingsRate(_testUserId, DefaultCurrency.PLN.Id, start, end, ct);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, Assert.IsType<List<SavingsRate>>(okResult.Value).Single());
    }

    [Fact]
    public async Task GetSavingsRate_ForDifferentUser_ReturnsForbidden()
    {
        var result = await _controller.GetSavingsRate(_testUserId + 1, DefaultCurrency.PLN.Id, DateTime.Today, DateTime.Today, TestContext.Current.CancellationToken);

        Assert.IsType<ForbidResult>(result);
        _mockSavingsRateService.Verify(x => x.GetSavingsRate(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetMonthlySavingsRate_ReturnsRatesForAuthenticatedUser_AndForwardsCancellationToken()
    {
        var start = new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc);
        var expected = new SavingsRate { Start = start, End = end, Salary = 1000m, Spending = 700m };
        var ct = TestContext.Current.CancellationToken;
        _mockSavingsRateService.Setup(x => x.GetMonthlySavingsRates(_testUserId, DefaultCurrency.PLN, start, end, ct))
            .ReturnsAsync([expected]);

        var result = await _controller.GetMonthlySavingsRate(_testUserId, DefaultCurrency.PLN.Id, start, end, ct);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, Assert.IsAssignableFrom<IReadOnlyList<SavingsRate>>(okResult.Value).Single());
    }

    [Fact]
    public async Task GetMonthlySavingsRate_ForDifferentUserOrUnknownCurrency_ReturnsForbidOrNotFound()
    {
        var ct = TestContext.Current.CancellationToken;
        var forbidden = await _controller.GetMonthlySavingsRate(_testUserId + 1, DefaultCurrency.PLN.Id, DateTime.Today, DateTime.Today, ct);
        var notFound = await _controller.GetMonthlySavingsRate(_testUserId, 999, DateTime.Today, DateTime.Today, ct);

        Assert.IsType<ForbidResult>(forbidden);
        Assert.IsType<NotFoundResult>(notFound);
        _mockSavingsRateService.Verify(x => x.GetMonthlySavingsRates(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetMonthlyInvestmentRate_ReturnsRatesForAuthenticatedUser_AndForwardsCancellationToken()
    {
        var start = new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc);
        var expected = new InvestmentRate { Start = start, End = end, Salary = 1000m, InvestmentsChange = 250m };
        var ct = TestContext.Current.CancellationToken;
        _mockInvestmentRateService.Setup(x => x.GetMonthlyInvestmentRates(_testUserId, DefaultCurrency.PLN, start, end, ct))
            .ReturnsAsync([expected]);

        var result = await _controller.GetMonthlyInvestmentRate(_testUserId, DefaultCurrency.PLN.Id, start, end, ct);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, Assert.IsAssignableFrom<IReadOnlyList<InvestmentRate>>(okResult.Value).Single());
    }

    [Fact]
    public async Task GetMonthlyInvestmentRate_ForDifferentUserOrUnknownCurrency_ReturnsForbidOrNotFound()
    {
        var ct = TestContext.Current.CancellationToken;
        var forbidden = await _controller.GetMonthlyInvestmentRate(_testUserId + 1, DefaultCurrency.PLN.Id, DateTime.Today, DateTime.Today, ct);
        var notFound = await _controller.GetMonthlyInvestmentRate(_testUserId, 999, DateTime.Today, DateTime.Today, ct);

        Assert.IsType<ForbidResult>(forbidden);
        Assert.IsType<NotFoundResult>(notFound);
        _mockInvestmentRateService.Verify(x => x.GetMonthlyInvestmentRates(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(12)]
    public async Task GetMonthlyRates_InvalidRange_ReturnsBadRequest(int endMonthOffset)
    {
        var start = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(endMonthOffset);
        var ct = TestContext.Current.CancellationToken;

        Assert.IsType<BadRequestObjectResult>(
            await _controller.GetMonthlySavingsRate(_testUserId, DefaultCurrency.PLN.Id, start, end, ct));
        Assert.IsType<BadRequestObjectResult>(
            await _controller.GetMonthlyInvestmentRate(_testUserId, DefaultCurrency.PLN.Id, start, end, ct));

        _mockSavingsRateService.VerifyNoOtherCalls();
        _mockInvestmentRateService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetNetWorth_ReturnsNotNull()
    {
        // Arrange
        DateTime date = new(2000, 1, 1);
        _mockNetWorthService.Setup(repo => repo.GetNetWorthPoint(_testUserId, DefaultCurrency.PLN, date)).ReturnsAsync(new TimeSeriesModel(date, 1));

        // Act
        var result = await _controller.GetNetWorth(_testUserId, DefaultCurrency.PLN.Id, date, TestContext.Current.CancellationToken);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1m, Assert.IsType<decimal>(okResult.Value));
    }

    [Fact]
    public async Task GetNetWorth_ReturnsSingleElement()
    {
        // Arrange
        DateTime startDate = new(2000, 1, 1);
        DateTime endDate = new(2000, 2, 1);
        _mockNetWorthService.Setup(repo => repo.GetNetWorthSeries(_testUserId, DefaultCurrency.PLN, startDate, endDate, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TimeSeriesModel(startDate, 1)]);

        // Act
        var result = await _controller.GetNetWorth(_testUserId, DefaultCurrency.PLN.Id, startDate, endDate, TestContext.Current.CancellationToken);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        var returnValue = Assert.IsType<Dictionary<DateTime, decimal>>(okResult.Value);
        Assert.Single(returnValue);
    }

    [Fact]
    public async Task GetInflow_ReturnsSingleElement()
    {
        // Arrange
        DateTime startDate = new(2000, 1, 1);
        DateTime endDate = new(2000, 2, 1);
        _mockBalanceService.Setup(repo => repo.GetInflow(_testUserId, DefaultCurrency.PLN, startDate, endDate)).ReturnsAsync([new()]);

        // Act
        var result = await _controller.GetInflow(_testUserId, DefaultCurrency.PLN.Id, startDate, endDate, null, TestContext.Current.CancellationToken);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        var returnValue = Assert.IsType<List<TimeSeriesModel>>(okResult.Value);
        Assert.Single(returnValue);
    }

    [Fact]
    public async Task GetOutflow_ReturnsSingleElement()
    {
        // Arrange
        DateTime startDate = new(2000, 1, 1);
        DateTime endDate = new(2000, 2, 1);
        _mockBalanceService.Setup(repo => repo.GetOutflow(_testUserId, DefaultCurrency.PLN, startDate, endDate)).ReturnsAsync([new()]);

        // Act
        var result = await _controller.GetOutflow(_testUserId, DefaultCurrency.PLN.Id, startDate, endDate, null, TestContext.Current.CancellationToken);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        var returnValue = Assert.IsType<List<TimeSeriesModel>>(okResult.Value);
        Assert.Single(returnValue);
    }

    [Fact]
    public async Task GetClosingBalance_ReturnsSingleElement()
    {
        // Arrange
        DateTime startDate = new(2000, 1, 1);
        DateTime endDate = new(2000, 2, 1);
        _mockBalanceService.Setup(repo => repo.GetClosingBalance(_testUserId, DefaultCurrency.PLN, startDate, endDate, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync([new()]);

        // Act
        var result = await _controller.GetClosingBalance(_testUserId, DefaultCurrency.PLN.Id, startDate, endDate, null, TestContext.Current.CancellationToken);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        var returnValue = Assert.IsType<List<TimeSeriesModel>>(okResult.Value);
        Assert.Single(returnValue);
    }

    [Fact]
    public async Task GetNetCashFlow_KeepsSeriesBodyAndReportsSkippedCurrenciesInHeader()
    {
        DateTime startDate = new(2000, 1, 1);
        DateTime endDate = new(2000, 2, 1);
        _mockBalanceService.Setup(repo => repo.GetNetCashFlow(_testUserId, DefaultCurrency.PLN, startDate, endDate, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()))
            .Callback<int, Currency, DateTime, DateTime, ISet<string>, CancellationToken>((_, _, _, _, codes, _) => codes.UnionWith(["USD", "EUR", "usd", "X\r\n"]))
            .ReturnsAsync([new()]);

        var result = await _controller.GetNetCashFlow(_testUserId, DefaultCurrency.PLN.Id, startDate, endDate, null, TestContext.Current.CancellationToken);

        Assert.Equal("EUR, USD", _controller.Response.Headers[MoneyFlowHeaders.SkippedCurrencies].ToString());
        var okResult = Assert.IsType<OkObjectResult>(result);
        var returnValue = Assert.IsType<List<TimeSeriesModel>>(okResult.Value);
        Assert.Single(returnValue);
    }

    [Fact]
    public async Task GetCapital_ReturnsSingleElement()
    {
        DateTime startDate = new(2000, 1, 1);
        DateTime endDate = new(2000, 2, 1);
        _mockBalanceService.Setup(repo => repo.GetCapital(_testUserId, DefaultCurrency.PLN, startDate, endDate)).ReturnsAsync([new()]);

        var result = await _controller.GetCapital(_testUserId, DefaultCurrency.PLN.Id, startDate, endDate, null, TestContext.Current.CancellationToken);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var returnValue = Assert.IsType<List<TimeSeriesModel>>(okResult.Value);
        Assert.Single(returnValue);
    }
}
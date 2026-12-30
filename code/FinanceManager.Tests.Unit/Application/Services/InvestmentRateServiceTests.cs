using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.MoneyFlow.InvestmentRate;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class InvestmentRateServiceTests
{
    private readonly DateTime _startDate = new(DateTime.UtcNow.Year - 1, 1, 1);
    private readonly DateTime _endDate = DateTime.UtcNow;

    private readonly InvestmentRateService _investmentRateService;
    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<IFinancialLabelsRepository> _financialLabelsRepositoryMock = new();
    private readonly Mock<IInvestmentTransactionRepository> _investmentTransactionRepositoryMock = new();
    private readonly Mock<ICurrencyRepository> _currencyRepositoryMock = new();
    private readonly Mock<ICurrencyExchangeService> _currencyExchangeServiceMock = new();

    public InvestmentRateServiceTests()
    {
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        _currencyRepositoryMock
            .Setup(x => x.GetCurrencies(It.IsAny<CancellationToken>()))
            .Returns(new[] { DefaultCurrency.PLN, DefaultCurrency.USD }.ToAsyncEnumerable());

        _investmentRateService = new InvestmentRateService(
            _ledger,
            _financialLabelsRepositoryMock.Object,
            _investmentTransactionRepositoryMock.Object,
            _currencyRepositoryMock.Object,
            new MoneyFlowRateCache(_currencyExchangeServiceMock.Object));
    }

    [Fact]
    public async Task GetInvestmentRate_ReturnsInvestmentRate()
    {
        // Arrange
        var userId = 1;
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());

        _ledger.Add(DefaultCurrency.PLN.Id, _startDate, 1000, [salaryLabel.Id]);
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(userId, DateOnly.FromDateTime(_startDate), DateOnly.FromDateTime(_endDate), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Transaction(userId, _startDate, InvestmentTransactionType.Buy, 2m, 5m)]);

        // Act
        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, _startDate, _endDate, TestContext.Current.CancellationToken).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(result);
        Assert.Equal(1000, result.First().Salary);
        Assert.Equal(10, result.First().InvestmentsChange);
    }

    [Fact]
    public async Task GetInvestmentRate_SalaryPaidInEarlierMonth_ReportsZeroSalaryAndNoRate()
    {
        // The salary for the current month has not arrived yet — the last one landed in the previous
        // month — but investments were made this month. The earlier salary must not be carried into
        // this month: the month reports 0 salary, the real investments, and no rate at all.
        // Arrange
        var userId = 1;
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());

        var monthStart = new DateTime(_endDate.Year, _endDate.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var salaryDate = monthStart.AddMonths(-1).AddDays(25);

        _ledger.Add(DefaultCurrency.PLN.Id, salaryDate, 9456.88m, [salaryLabel.Id]);

        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(userId, DateOnly.FromDateTime(monthStart), DateOnly.FromDateTime(_endDate), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Transaction(userId, monthStart, InvestmentTransactionType.Buy, 5m, 100m)]);

        // Act
        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, monthStart, _endDate, TestContext.Current.CancellationToken).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var rate = Assert.Single(result);
        Assert.Equal(0, rate.Salary);
        Assert.Equal(500, rate.InvestmentsChange);
        Assert.False(rate.HasRate);
        Assert.Null(rate.GetPercentage());
    }

    [Fact]
    public async Task GetInvestmentRate_WithoutSalaryLabel_ReportsInvestmentChangeWithoutRate()
    {
        var otherLabel = new FinancialLabel { Id = 2, Name = "Bonus" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { otherLabel }.ToAsyncEnumerable());
        // Without the label no income may count, not all of it.
        _ledger.Add(DefaultCurrency.PLN.Id, _startDate, 1000m, [otherLabel.Id]);
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(1, DateOnly.FromDateTime(_startDate), DateOnly.FromDateTime(_endDate), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Transaction(1, _startDate, InvestmentTransactionType.Buy, 1m, 250m)]);

        var result = await _investmentRateService.GetInvestmentRate(1, DefaultCurrency.PLN, _startDate, _endDate, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        var rate = Assert.Single(result);
        Assert.Equal(0m, rate.Salary);
        Assert.Equal(250m, rate.InvestmentsChange);
        Assert.Null(rate.GetPercentage());
    }

    [Fact]
    public async Task GetInvestmentRate_DuplicateSalaryLabels_CountsEachEntryOnce()
    {
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>()))
            .Returns(new[] { new FinancialLabel { Id = 1, Name = "Salary" }, new FinancialLabel { Id = 2, Name = "salary" } }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, _startDate, 1000m, [1]).Add(DefaultCurrency.PLN.Id, _startDate, 200m, [2]).Add(DefaultCurrency.PLN.Id, _startDate, 30m, [1, 2]);

        var result = await _investmentRateService.GetInvestmentRate(1, DefaultCurrency.PLN, _startDate, _endDate, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1230m, Assert.Single(result).Salary);
    }

    [Fact]
    public async Task GetInvestmentRate_NoSalaryFound_StillReportsInvestmentChange()
    {
        // No salary anywhere (window or lookback), but the investments did change — the change must
        // still be reported instead of the month silently disappearing from the series.
        // Arrange
        var userId = 1;
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());

        var monthStart = new DateTime(_endDate.Year, _endDate.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(userId, DateOnly.FromDateTime(monthStart), DateOnly.FromDateTime(_endDate), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Transaction(userId, monthStart, InvestmentTransactionType.Buy, 1m, 250m)]);

        // Act
        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, monthStart, _endDate, TestContext.Current.CancellationToken).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var rate = Assert.Single(result);
        Assert.Equal(0, rate.Salary);
        Assert.Equal(250, rate.InvestmentsChange);
        Assert.False(rate.HasRate);
        Assert.Null(rate.GetPercentage());
    }

    [Fact]
    public async Task GetInvestmentRate_MonthWithNoActivity_ReturnsEmpty()
    {
        // The user's most recent transactions are months old: the queried month has no salary and no
        // investment purchases. Nothing happened, so there is nothing to report for the month.
        // Arrange
        var userId = 1;
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());

        var monthStart = new DateTime(_endDate.Year, _endDate.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var salaryDate = monthStart.AddMonths(-3).AddDays(9);

        _ledger.Add(DefaultCurrency.PLN.Id, salaryDate, 1000, [salaryLabel.Id]);

        // Act
        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, monthStart, _endDate, TestContext.Current.CancellationToken).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetInvestmentRate_NoSalaryAndNoInvestmentChange_ReturnsEmpty()
    {
        // Arrange
        var userId = 1;
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());

        // Act
        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, _startDate, _endDate, TestContext.Current.CancellationToken).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetInvestmentRate_BuysSellsAndFees_ReturnsNetContributions()
    {
        var userId = 1;
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());

        _ledger.Add(DefaultCurrency.PLN.Id, _startDate, 1000m, [salaryLabel.Id]);
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(userId, DateOnly.FromDateTime(_startDate), DateOnly.FromDateTime(_endDate), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                Transaction(userId, _startDate, InvestmentTransactionType.Buy, 10m, 100m, 10m),
                Transaction(userId, _endDate, InvestmentTransactionType.Sell, 2m, 100m, 5m),
            ]);

        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, _startDate, _endDate, TestContext.Current.CancellationToken).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

        var rate = Assert.Single(result);
        Assert.Equal(815m, rate.InvestmentsChange);
        Assert.Equal(0.815m, rate.GetPercentage());
    }

    [Fact]
    public async Task GetInvestmentRate_ConvertsTransactionCurrency_AndCachesCurrenciesAndFxRange()
    {
        var userId = 1;
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(userId, DateOnly.FromDateTime(_startDate), DateOnly.FromDateTime(_endDate), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                Transaction(userId, _startDate, InvestmentTransactionType.Buy, 10m, 10m, 2m, "USD"),
                Transaction(userId, _startDate.AddDays(1), InvestmentTransactionType.Buy, 5m, 10m, 0m, "USD"),
            ]);
        _currencyExchangeServiceMock
            .Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, It.Is<Currency>(c => c.ShortName == "PLN"), _startDate.Date.AddDays(-7), _startDate.Date.AddDays(1), It.IsAny<CancellationToken>()))
            .ReturnsAsync([(_startDate.Date, 4m), (_startDate.Date.AddDays(1), 4m)]);

        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, _startDate, _endDate, TestContext.Current.CancellationToken).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

        var rate = Assert.Single(result);
        Assert.Equal(608m, rate.InvestmentsChange);
        // Existing USD resolved from GetCurrencies cache once without per-trade GetOrAdd or point FX calls.
        _currencyRepositoryMock.Verify(x => x.GetCurrencies(It.IsAny<CancellationToken>()), Times.Once);
        _currencyRepositoryMock.Verify(x => x.GetOrAdd(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        _currencyExchangeServiceMock.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, _startDate.Date.AddDays(-7), _startDate.Date.AddDays(1), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetInvestmentRate_OpenEndedRange_LoadsRatesOnlyAroundTheForeignEntries()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
        var last = first.AddDays(10);
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(Array.Empty<FinancialLabel>().ToAsyncEnumerable());
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(1, DateOnly.MinValue, DateOnly.MaxValue, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                Transaction(1, first.AddYears(-20), InvestmentTransactionType.Buy, 1m, 1m, 0m, "PLN"),
                Transaction(1, first, InvestmentTransactionType.Buy, 1m, 100m, 0m, "USD"),
                Transaction(1, last, InvestmentTransactionType.Buy, 1m, 50m, 0m, "USD"),
            ]);
        _currencyExchangeServiceMock
            .Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, first.AddDays(-7), last, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(first, 4m)]);

        var result = Assert.Single(await _investmentRateService.GetInvestmentRate(1, DefaultCurrency.PLN, DateTime.MinValue, DateTime.MaxValue, ct).ToListAsync(ct));

        Assert.Equal(601m, result.InvestmentsChange);
    }

    [Fact]
    public async Task GetInvestmentRate_UnknownCurrencyCode_CallsGetOrAddOnceForMultipleTrades()
    {
        var userId = 1;
        var eur = new Currency(2, "EUR", "€");
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());
        _currencyRepositoryMock.Setup(x => x.GetOrAdd("EUR", "EUR", It.IsAny<CancellationToken>())).ReturnsAsync(eur);
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(userId, DateOnly.FromDateTime(_startDate), DateOnly.FromDateTime(_endDate), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                Transaction(userId, _startDate, InvestmentTransactionType.Buy, 1m, 100m, 0m, "EUR"),
                Transaction(userId, _startDate.AddDays(2), InvestmentTransactionType.Buy, 2m, 100m, 0m, "EUR"),
            ]);
        _currencyExchangeServiceMock
            .Setup(x => x.GetExchangeRateAsync(eur, DefaultCurrency.PLN, _startDate.Date.AddDays(-7), _startDate.Date.AddDays(2), It.IsAny<CancellationToken>()))
            .ReturnsAsync([(_startDate.Date, 4.5m)]);

        var result = await _investmentRateService.GetInvestmentRate(userId, DefaultCurrency.PLN, _startDate, _endDate, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1350m, Assert.Single(result).InvestmentsChange);
        _currencyRepositoryMock.Verify(x => x.GetOrAdd("EUR", "EUR", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetMonthlyInvestmentRates_BucketsTwelveMonthsAndCarriesForwardWeekendRate()
    {
        var start = new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 7, 20, 13, 45, 30, DateTimeKind.Utc);
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, new DateTime(2025, 8, 10, 0, 0, 0, DateTimeKind.Utc), 5000m, [salaryLabel.Id])
            .Add(DefaultCurrency.PLN.Id, new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc), 6000m, [salaryLabel.Id]);
        _investmentTransactionRepositoryMock
            .Setup(x => x.GetByUser(1, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                Transaction(1, new DateTime(2025, 8, 11, 0, 0, 0, DateTimeKind.Utc), InvestmentTransactionType.Buy, 2m, 100m, 0m, "PLN"),
                Transaction(1, new DateTime(2026, 7, 18, 0, 0, 0, DateTimeKind.Utc), InvestmentTransactionType.Buy, 2m, 100m, 0m, "USD"),
            ]);
        _currencyExchangeServiceMock
            .Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.Date.AddDays(-7), end.Date, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc), 4.10m)]);

        var months = await _investmentRateService.GetMonthlyInvestmentRates(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(12, months.Count);
        Assert.Equal((5000m, 200m), (months[0].Salary, months[0].InvestmentsChange));
        Assert.All(months.Skip(1).Take(10), m => Assert.Equal((0m, 0m), (m.Salary, m.InvestmentsChange)));
        Assert.Equal((6000m, 820m), (months[^1].Salary, months[^1].InvestmentsChange));
        _currencyExchangeServiceMock.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.Date.AddDays(-7), end.Date, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetMonthlyInvestmentRates_WhenCancelled_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _investmentRateService.GetMonthlyInvestmentRates(1, DefaultCurrency.PLN, _startDate, _endDate, cts.Token));
    }

    [Fact]
    public async Task GetInvestmentRate_CountsSalaryOnWindowEndAndIgnoresOtherEntries()
    {
        // The salary posted exactly on the window end counts; unlabelled income and a salary after the window do not.
        var salaryLabel = new FinancialLabel { Id = 1, Name = "Salary" };
        _financialLabelsRepositoryMock.Setup(repo => repo.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salaryLabel }.ToAsyncEnumerable());
        var end = new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(DefaultCurrency.PLN.Id, end, 1000m, [salaryLabel.Id])
            .Add(DefaultCurrency.PLN.Id, end.AddDays(-1), 700m)
            .Add(DefaultCurrency.PLN.Id, end.AddDays(1), 5000m, [salaryLabel.Id]);

        var result = await _investmentRateService.GetInvestmentRate(-7, DefaultCurrency.PLN, end.AddDays(-27), end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1000m, Assert.Single(result).Salary);
    }

    private static InvestmentTransaction Transaction(
        int userId,
        DateTime date,
        InvestmentTransactionType type,
        decimal quantity,
        decimal unitPrice,
        decimal fee = 0m,
        string currency = "PLN") => new()
        {
            UserId = userId,
            Type = type,
            Quantity = quantity,
            UnitPrice = unitPrice,
            Fee = fee,
            Currency = currency,
            TradeDate = DateOnly.FromDateTime(date),
        };
}
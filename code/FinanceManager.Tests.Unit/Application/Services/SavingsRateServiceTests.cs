using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.MoneyFlow.SavingsRate;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class SavingsRateServiceTests
{
    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<IFinancialLabelsRepository> _labels = new();
    private readonly Mock<ICurrencyRepository> _currencies = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private readonly SavingsRateService _service;

    public SavingsRateServiceTests()
    {
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { new FinancialLabel { Id = 1, Name = "Salary" } }.ToAsyncEnumerable());
        _currencies.Setup(x => x.GetCurrencies(It.IsAny<CancellationToken>())).Returns(new[] { DefaultCurrency.PLN, DefaultCurrency.USD }.ToAsyncEnumerable());
        _service = new SavingsRateService(_ledger, _labels.Object, _currencies.Object, new MoneyFlowRateCache(_exchange.Object));
    }

    [Fact]
    public async Task GetSavingsRate_ConvertsInWindowSalaryAndSpending_AndSeparatesInvestmentOutflows()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);
        var salary = new FinancialLabel { Id = 1, Name = "Salary" };
        var investment = new FinancialLabel { Id = 2, Name = "Investments", Classifications = [new() { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = FinancialLabelClassificationCatalog.InvestmentValue }] };
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salary, investment }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.USD.Id, start.AddDays(-1), 10000m, [salary.Id])
            .Add(DefaultCurrency.USD.Id, start, 10000m, [salary.Id])
            .Add(DefaultCurrency.USD.Id, start.AddDays(1), -7000m)
            .Add(DefaultCurrency.USD.Id, start.AddDays(2), -1000m, [investment.Id]);
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.AddDays(-7), start.AddDays(2), It.IsAny<CancellationToken>()))
            .ReturnsAsync([(start, 4m), (start.AddDays(1), 4m), (start.AddDays(2), 4m)]);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(40000m, result.Salary);
        Assert.Equal(28000m, result.Spending);
        Assert.Equal(4000m, result.Invested);
        Assert.Equal(12000m, result.Saved);
        Assert.Equal(8000m, result.Left);
        Assert.Equal(0.3m, result.GetPercentage());
        // Batched into a single range lookup for USD -> PLN instead of per-entry point lookups.
        _exchange.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.AddDays(-7), start.AddDays(2), It.IsAny<CancellationToken>()), Times.Once);
        _exchange.Verify(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Fact]
    public async Task GetSavingsRate_OpenEndedRange_LoadsRatesOnlyAroundTheForeignEntries()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
        var last = first.AddDays(10);
        _ledger.Add(DefaultCurrency.PLN.Id, first.AddYears(-20), -1m)
            .Add(DefaultCurrency.USD.Id, first, -100m)
            .Add(DefaultCurrency.USD.Id, last, -50m);
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, first.AddDays(-7), last, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(first, 4m)]);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, DateTime.MinValue, DateTime.MaxValue, ct).ToListAsync(ct));

        Assert.Equal(601m, result.Spending);
    }

    [Fact]
    public async Task GetSavingsRate_WeekendForeignEntry_CarriesForwardFridayRate()
    {
        var start = new DateTime(2026, 7, 18, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc);
        var friday = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var saturday = new DateTime(2026, 7, 18, 0, 0, 0, DateTimeKind.Utc);
        var sunday = new DateTime(2026, 7, 19, 0, 0, 0, DateTimeKind.Utc);
        var investment = new FinancialLabel { Id = 2, Name = "Investments", Classifications = [new() { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = FinancialLabelClassificationCatalog.InvestmentValue }] };
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { new FinancialLabel { Id = 1, Name = "Salary" }, investment }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, saturday, 1000m, [1])
            .Add(DefaultCurrency.USD.Id, saturday, -100m)
            .Add(DefaultCurrency.USD.Id, sunday, -50m, [investment.Id]);
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.AddDays(-7), sunday, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(friday, 4.10m)]);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1000m, result.Salary);
        Assert.Equal(410m, result.Spending);
        Assert.Equal(205m, result.Invested);
    }

    [Fact]
    public async Task GetMonthlySavingsRates_BucketsTwelveMonthsWithSingleFxRangeAndMatchesSingleMonthParity()
    {
        var start = new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 7, 20, 13, 45, 30, DateTimeKind.Utc);
        var salary = new FinancialLabel { Id = 1, Name = "Salary" };
        var investment = new FinancialLabel { Id = 2, Name = "Investments", Classifications = [new() { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = FinancialLabelClassificationCatalog.InvestmentValue }] };
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salary, investment }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, new DateTime(2025, 8, 5, 0, 0, 0, DateTimeKind.Utc), 5000m, [salary.Id])
            .Add(DefaultCurrency.USD.Id, new DateTime(2025, 8, 6, 0, 0, 0, DateTimeKind.Utc), -100m)
            .Add(DefaultCurrency.USD.Id, new DateTime(2026, 7, 18, 0, 0, 0, DateTimeKind.Utc), -50m, [investment.Id])
            .Add(DefaultCurrency.PLN.Id, new DateTime(2026, 7, 10, 0, 0, 0, DateTimeKind.Utc), 6000m, [salary.Id]);
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.Date.AddDays(-7), end.Date, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                (new DateTime(2025, 8, 6, 0, 0, 0, DateTimeKind.Utc), 4.00m),
                (new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc), 4.10m),
            ]);

        var months = await _service.GetMonthlySavingsRates(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(12, months.Count);
        Assert.Equal(new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc), months[0].Start);
        Assert.Equal(5000m, months[0].Salary);
        Assert.Equal(400m, months[0].Spending);
        Assert.Equal(0m, months[0].Invested);
        Assert.All(months.Skip(1).Take(10), m => Assert.Equal((0m, 0m, 0m), (m.Salary, m.Spending, m.Invested)));
        Assert.Equal(end, months[^1].End);
        Assert.Equal(6000m, months[^1].Salary);
        Assert.Equal(0m, months[^1].Spending);
        Assert.Equal(205m, months[^1].Invested);
        _exchange.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.Date.AddDays(-7), end.Date, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetMonthlySavingsRates_WhenCancelled_StopsBeforeLoadingData()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _service.GetMonthlySavingsRates(1, DefaultCurrency.PLN, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), cts.Token));
        _exchange.Verify(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetSavingsRate_OnlyInvestmentOutflows_AreReportedAndInflowsAreNot()
    {
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        var investment = new FinancialLabel { Id = 2, Name = "Investments", Classifications = [new() { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = FinancialLabelClassificationCatalog.InvestmentValue }] };
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { investment }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, start, -300m, [investment.Id]).Add(DefaultCurrency.PLN.Id, start, 80m, [investment.Id]);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(300m, result.Invested);
        Assert.Equal(0m, result.Spending);
        Assert.False(result.HasRate);
    }

    [Fact]
    public async Task GetSavingsRate_NegativeSalaryEntryAlsoCountsAsSpending()
    {
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        var salary = new FinancialLabel { Id = 1, Name = "Salary" };
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salary }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, start, -100m, [salary.Id]);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(-100m, result.Salary);
        Assert.Equal(100m, result.Spending);
    }

    [Theory]
    [InlineData(1000, "Salary", null)]
    [InlineData(-1000, "Investments", FinancialLabelClassificationCatalog.InvestmentValue)]
    public async Task GetSavingsRate_RelevantEntryWithoutExchangeRateThrows(int amount, string labelName, string? classification)
    {
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        var label = new FinancialLabel
        {
            Id = 1,
            Name = labelName,
            Classifications = classification is null ? [] : [new() { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = classification }]
        };
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { label }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.USD.Id, start, amount, [label.Id]);
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start.AddDays(-7), start, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetSavingsRate_NoSalaryButSpending_ReturnsUndefinedRate()
    {
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        _ledger.Add(DefaultCurrency.PLN.Id, start, -100m);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0m, result.Salary);
        Assert.False(result.HasRate);
        Assert.Null(result.GetPercentage());
    }

    [Fact]
    public async Task GetSavingsRate_WithoutSalaryLabel_ReportsSpendingWithoutRate()
    {
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { new FinancialLabel { Id = 2, Name = "Bonus" } }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, start, 1000m, [2]).Add(DefaultCurrency.PLN.Id, start, -100m);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0m, result.Salary);
        Assert.Equal(100m, result.Spending);
        Assert.Null(result.GetPercentage());
    }

    [Fact]
    public async Task GetSavingsRate_DuplicateSalaryLabels_CountsEachEntryOnce()
    {
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>()))
            .Returns(new[] { new FinancialLabel { Id = 1, Name = "Salary" }, new FinancialLabel { Id = 2, Name = "salary" } }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, start, 1000m, [1]).Add(DefaultCurrency.PLN.Id, start, 200m, [2]).Add(DefaultCurrency.PLN.Id, start, 30m, [1, 2]);

        var result = Assert.Single(await _service.GetSavingsRate(1, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1230m, result.Salary);
    }

    [Fact]
    public async Task GetSavingsRate_GuestOwnerWithUnlinkedEntries_IsCounted()
    {
        // Guest owners have negative ids and their entries are not linked to an account; PLN is currency id 0.
        var start = new DateTime(2026, 1, 1);
        var end = start.AddMonths(1);
        var salary = new FinancialLabel { Id = 1, Name = "Salary" };
        _labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { salary }.ToAsyncEnumerable());
        _ledger.Add(DefaultCurrency.PLN.Id, start, 5000m, [salary.Id], "Monthly salary")
            .Add(DefaultCurrency.PLN.Id, end, -250m);

        var result = Assert.Single(await _service.GetSavingsRate(-12, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(5000m, result.Salary);
        Assert.Equal(250m, result.Spending);
    }
}
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.MoneyFlow.Controllers;

[Trait("Category", "Integration")]
public class MoneyFlowControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider), IDisposable
{
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private TestDatabase _testDatabase = null!;
    private DateTime _nowUtc;
    private int _valueChange = 10;
    private int _value;

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _nowUtc = DateTime.UtcNow.Date;
        _testDatabase = new TestDatabase();

        // remove any registration for AppDbContext
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        services.AddSingleton(_testDatabase.Context);

#pragma warning disable CS0854
        var currencyRepoMock = new Mock<ICurrencyRepository>();
        currencyRepoMock.Setup(x => x.GetCurrencies(It.IsAny<CancellationToken>())).Returns(new[] { DefaultCurrency.PLN, DefaultCurrency.USD }.ToAsyncEnumerable());
        currencyRepoMock.Setup(x => x.GetCurrency(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CancellationToken _) => new[] { DefaultCurrency.PLN, DefaultCurrency.USD }.FirstOrDefault(c => c.Id == id));
#pragma warning restore CS0854

        services.AddSingleton(currencyRepoMock.Object);
        services.AddSingleton(_exchange.Object);
    }

    private static BondDetails CreateBondDetails(int id, DateTime nowUtc, decimal unitValue = 1m)
    {
        var calculationMethod = new BondCalculationMethod
        {
            Id = id,
            DateOperator = DateOperator.UntilDate,
            DateValue = DateOnly.FromDateTime(nowUtc.AddYears(1)).ToString("yyyy-MM-dd"),
            Rate = 0.0365m
        };

        return new BondDetails(
            $"Bond {id}",
            "Test Issuer",
            DateOnly.FromDateTime(nowUtc.AddYears(-1)),
            DateOnly.FromDateTime(nowUtc.AddYears(5)),
            [calculationMethod],
            unitValue: unitValue)
        { Id = id };
    }

    [Fact]
    public async Task MonthlyInvesting_UsesOwnerBondPrincipalWithoutSalary()
    {
        var ct = TestContext.Current.CancellationToken;
        Authorize("TestUser", 1, UserRole.User);
        var client = new MoneyFlowHttpClient(Client);
        var bond = CreateBondDetails(7, _nowUtc, 100m);
        _testDatabase.Context.Bonds.Add(bond);
        _testDatabase.Context.BondEntries.AddRange(
            new BondEntry(1, _nowUtc, 3m, bond.Id) { UserId = 1 },
            new BondEntry(2, _nowUtc, -1m, bond.Id) { UserId = 1 },
            new BondEntry(3, _nowUtc, 8m, bond.Id) { UserId = 2 });
        await _testDatabase.Context.SaveChangesAsync(ct);

        var result = await client.GetMonthlyInvesting(1, DefaultCurrency.PLN.Id, ct);
        Assert.Equal(12, result.Amounts.Length);
        Assert.Equal(200m, result.Amounts[^1]);
        Assert.Equal(200m, result.Average);
        Assert.Equal(1, result.Streak);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("api/MoneyFlow/GetMonthlyInvesting?userId=1&currencyId=9999", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client.GetAsync("api/MoneyFlow/GetMonthlyInvesting?userId=2&currencyId=0", ct)).StatusCode);
    }

    private async Task SeedCashEntries()
    {
        FinancialLabel salary = new() { Name = "salary" };
        _testDatabase.Context.FinancialLabels.Add(salary);
        _value = 0;

        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        for (DateTime i = _nowUtc.AddMonths(-2).Date; i <= _nowUtc; i = i.AddDays(1))
        {
            _value += _valueChange;
            _testDatabase.Context.CurrencyEntries.Add(new CashEntry(0, i, _valueChange)
            {
                UserId = 1,
                CurrencyId = DefaultCurrency.PLN.Id,
                Labels = [salary]
            });
        }

        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<Dictionary<DateTime, decimal>> GetNetWorthRange(DateTime start, DateTime end) =>
        (await Client.GetFromJsonAsync<Dictionary<DateTime, decimal>>(
            $"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{start:O}/{end:O}", TestContext.Current.CancellationToken))!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DashboardAndStandaloneCards_RevalueOpeningCashAndAccruedBonds_AndReportOnlySkippedHoldings(bool hasRate)
    {
        var ct = TestContext.Current.CancellationToken;
        var start = new DateTime(2024, 6, 3, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddDays(1);
        var opening = start.AddDays(-1);
        var bond = CreateBondDetails(7, start, unitValue: 100m);
        bond.Currency = DefaultCurrency.USD;
        _testDatabase.Context.Bonds.Add(bond);
        _testDatabase.Context.CurrencyEntries.AddRange(
            new CashEntry(1, opening, 100m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(2, opening, 10m) { UserId = 1, CurrencyId = DefaultCurrency.USD.Id },
            new CashEntry(3, opening, 999m) { UserId = 2, CurrencyId = DefaultCurrency.USD.Id });
        _testDatabase.Context.BondEntries.Add(new BondEntry(1, opening, 1m, bond.Id) { UserId = 1 });
        await _testDatabase.Context.SaveChangesAsync(ct);
        Authorize("TestUser", 1, UserRole.User);
        List<(DateTime Date, decimal? Value)> rates = hasRate ? [(start, 4m), (end, 5m)] : [];
        _exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "USD"),
            It.Is<Currency>(c => c.ShortName == "PLN"), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .ReturnsAsync((Currency _, Currency _, DateTime from, DateTime to) =>
                rates.Where(r => r.Date >= from && r.Date <= to).ToList());
        _exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "USD"),
            It.Is<Currency>(c => c.ShortName == "PLN"), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime from, DateTime to, CancellationToken _) =>
                rates.Where(r => r.Date >= from && r.Date <= to).ToList());

        var overview = await Client.GetFromJsonAsync<DashboardOverviewDto>(
            $"api/Dashboard/overview?userId=1&currencyId={DefaultCurrency.PLN.Id}&start={start:O}&end={end:O}", ct);
        // No flows in the window. The bond accrues one cent each day and the rate moves from 4 to 5.
        decimal[] expected = hasRate ? [540.04m, 650.10m] : [100m, 100m];
        string[] skipped = hasRate ? [] : ["USD"];
        Assert.NotNull(overview);
        Assert.Equal(expected, overview.NetWorthSeries.Select(p => p.Value));
        Assert.Equal(expected, overview.ClosingBalanceSeries.Select(p => p.Value));
        Assert.Equal(skipped, overview.NetWorthSkippedCurrencies);
        Assert.Equal(skipped, overview.ClosingBalanceSkippedCurrencies);
        Assert.Empty(overview.NetCashFlowSkippedCurrencies);
        Assert.All(overview.NetCashFlowSeries, p => Assert.Equal(0m, p.Value));

        var client = new MoneyFlowHttpClient(Client);
        var worth = await client.GetNetWorthSummary(1, DefaultCurrency.PLN, start, end);
        var closing = await client.GetClosingBalanceSummary(1, DefaultCurrency.PLN, start, end);
        Assert.Equal(expected, worth.Series.OrderBy(p => p.DateTime).Select(p => p.Value));
        Assert.Equal(expected, closing.Series.OrderBy(p => p.DateTime).Select(p => p.Value));
        Assert.Equal(skipped, worth.SkippedCurrencies);
        Assert.Equal(skipped, closing.SkippedCurrencies);
        var point = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{end:O}", ct);
        Assert.Equal(expected[1], point);
    }

    [Fact]
    public async Task GetNetWorth_SingleDate_ReturnsValue()
    {
        await SeedCashEntries();
        Authorize("TestUser", 1, UserRole.User);

        var result = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{_nowUtc:O}", TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(_value, result);
    }

    [Fact]
    public async Task GetInflow_ReturnsList()
    {
        await SeedCashEntries();
        Authorize("TestUser", 1, UserRole.User);
        int days = 7;

        var result = await new MoneyFlowHttpClient(Client).GetInflow(1, DefaultCurrency.PLN, _nowUtc.AddDays(-days), _nowUtc);

        Assert.NotNull(result);
        Assert.All(result, x => Assert.Equal(_valueChange, x.Value));
    }

    [Fact]
    public async Task GetOutflow_ReturnsList()
    {
        await SeedCashEntries();
        Authorize("TestUser", 1, UserRole.User);

        var result = await new MoneyFlowHttpClient(Client).GetOutflow(1, DefaultCurrency.PLN, _nowUtc.AddDays(-7), _nowUtc);

        Assert.NotNull(result);
        Assert.Equal(0, result.Sum(x => x.Value));
    }

    [Fact]
    public async Task GetNetCashFlow_ReturnsList()
    {
        await SeedCashEntries();
        Authorize("TestUser", 1, UserRole.User);
        int days = 7;

        var result = await new MoneyFlowHttpClient(Client).GetNetCashFlow(1, DefaultCurrency.PLN, _nowUtc.AddDays(-days), _nowUtc);

        Assert.NotNull(result);
        Assert.All(result, x => Assert.Equal(_valueChange, x.Value));
        Assert.Equal((days + 1) * _valueChange, result.Sum(x => x.Value));
    }

    [Fact]
    public async Task GetClosingBalance_ReturnsDailyClosingBalances()
    {
        await SeedCashEntries();
        Authorize("TestUser", 1, UserRole.User);
        int days = 7;

        var result = await new MoneyFlowHttpClient(Client).GetClosingBalance(1, DefaultCurrency.PLN, _nowUtc.AddDays(-days), _nowUtc);

        Assert.NotNull(result);
        Assert.Equal(days + 1, result.Count);
        Assert.Equal(_value - (days * _valueChange), result.First(x => x.DateTime == _nowUtc.AddDays(-days)).Value);
        Assert.Equal(_value, result.First(x => x.DateTime == _nowUtc).Value);
    }

    [Fact]
    public async Task GetLabelsValue_SplitsSpendingAndOpensOnlyOwnerPayments()
    {
        var ct = TestContext.Current.CancellationToken;
        FinancialLabel food = new() { Name = "Food" };
        FinancialLabel home = new() { Name = "Home" };
        _testDatabase.Context.CurrencyEntries.AddRange(
            new CashEntry(0, _nowUtc, -10m) { UserId = 1, CurrencyId = 0, Labels = [food, home] },
            new CashEntry(0, _nowUtc, -8m) { UserId = 1, CurrencyId = 0 },
            new CashEntry(0, _nowUtc, -5m) { UserId = 1, CurrencyId = 1 },
            new CashEntry(0, _nowUtc, -100m) { UserId = 2, CurrencyId = 0, Labels = [food] });
        await _testDatabase.Context.SaveChangesAsync(ct);
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN,
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        Authorize("TestUser", 1, UserRole.User);
        var client = new MoneyFlowHttpClient(Client);
        var result = await client.GetLabelsValue(1, _nowUtc, ct: ct);
        Assert.Equal(["USD"], result.SkippedCurrencies);
        Assert.Equal([8m, 5m, 5m], result.Items.Select(x => x.Value));
        var payment = Assert.Single(await client.GetLabelPayments(1, _nowUtc, 0, food.Id, ct));
        Assert.Equal((5m, 10m), (payment.Share, payment.Payment));
        Assert.Equal(8m, Assert.Single(await client.GetLabelPayments(1, _nowUtc, 0, null, ct)).Share);
    }

    [Fact]
    public async Task GetSavingsRate_ReturnsList()
    {
        await SeedCashEntries();
        Authorize("TestUser", 1, UserRole.User);
        var start = _nowUtc.AddDays(-7);
        var url = $"api/MoneyFlow/GetSavingsRate?userId=1&currencyId={DefaultCurrency.PLN.Id}&start={start:O}&end={_nowUtc:O}";

        var result = await Client.GetFromJsonAsync<List<FinanceManager.Domain.MoneyFlow.Entities.SavingsRate>>(url, TestContext.Current.CancellationToken);

        var rate = Assert.Single(result!);
        Assert.Equal(8 * _valueChange, rate.Salary);
        Assert.Equal(0m, rate.Spending);
    }

    [Fact]
    public async Task GetSavingsRate_ReturnsInvestmentOutflowsApartFromSpending()
    {
        FinancialLabel salary = new() { Name = "Salary" };
        FinancialLabel investment = new()
        {
            Name = "Investment",
            Classifications = [new() { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = FinancialLabelClassificationCatalog.InvestmentValue }]
        };
        _testDatabase.Context.FinancialLabels.AddRange(salary, investment);
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _testDatabase.Context.CurrencyEntries.AddRange(
            new CashEntry(0, _nowUtc.AddDays(-3), 1000m) { Labels = [salary], UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(0, _nowUtc.AddDays(-2), -600m) { Labels = [], UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(0, _nowUtc.AddDays(-1), -250m) { Labels = [investment], UserId = 1, CurrencyId = DefaultCurrency.PLN.Id });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Authorize("TestUser", 1, UserRole.User);

        var result = Assert.Single(await new MoneyFlowHttpClient(Client).GetSavingsRate(1, DefaultCurrency.PLN, _nowUtc.AddDays(-7), _nowUtc)
            .ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal((1000m, 600m, 250m, 150m), (result.Salary, result.Spending, result.Invested, result.Left));
    }

    [Fact]
    public async Task LabelSavingsAndInvestmentReports_CountEntriesThatAreNotLinkedToAnAccount()
    {
        // Entries without an account belong to their owner; another owner's entry and an entry without a currency never count.
        FinancialLabel salary = new() { Name = "Salary" };
        _testDatabase.Context.FinancialLabels.Add(salary);
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _testDatabase.Context.CurrencyEntries.AddRange(
            new CashEntry(0, _nowUtc.AddDays(-2), 1000m) { Labels = [salary], UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(0, _nowUtc, -200m) { Labels = [], UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(0, _nowUtc.AddDays(-1), 5000m) { Labels = [salary], UserId = 2, CurrencyId = DefaultCurrency.PLN.Id });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Authorize("TestUser", 1, UserRole.User);
        var client = new MoneyFlowHttpClient(Client);
        var start = _nowUtc.AddDays(-7);

        var labels = await client.GetLabelsValue(1, _nowUtc, ct: TestContext.Current.CancellationToken);
        var savings = Assert.Single((await Client.GetFromJsonAsync<List<FinanceManager.Domain.MoneyFlow.Entities.SavingsRate>>(
            $"api/MoneyFlow/GetSavingsRate?userId=1&currencyId={DefaultCurrency.PLN.Id}&start={start:O}&end={_nowUtc:O}", TestContext.Current.CancellationToken))!);
        var investment = Assert.Single(await client.GetInvestmentRate(1, DefaultCurrency.PLN, start, _nowUtc).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(200m, Assert.Single(labels.Items).Value);
        Assert.Equal(1000m, savings.Salary);
        Assert.Equal(200m, savings.Spending);
        Assert.Equal(1000m, investment.Salary);
    }

    [Fact]
    public async Task GetInvestmentRate_ReturnsList()
    {
        await SeedCashEntries();
        Authorize("TestUser", 1, UserRole.User);
        int days = 7;

        var result = await new MoneyFlowHttpClient(Client).GetInvestmentRate(1, DefaultCurrency.USD, _nowUtc.AddDays(-days), _nowUtc).ToListAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.NotEmpty(result);
        Assert.Equal((1 + days) * _valueChange, result.First().Salary);
    }

    [Fact]
    public async Task GetMonthlySavingsAndInvestmentRate_ReturnTwelveMonthsWithWeekendCarryForwardAndSingleMonthParity()
    {
        var ct = TestContext.Current.CancellationToken;
        var rangeStart = new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        var rangeEnd = new DateTime(2026, 7, 20, 13, 45, 30, DateTimeKind.Utc);
        var friday = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var saturday = new DateTime(2026, 7, 18, 0, 0, 0, DateTimeKind.Utc);

        FinancialLabel salary = new() { Name = "Salary" };
        FinancialLabel investment = new()
        {
            Name = "Investment",
            Classifications = [new() { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = FinancialLabelClassificationCatalog.InvestmentValue }]
        };
        _testDatabase.Context.FinancialLabels.AddRange(salary, investment);
        await _testDatabase.Context.SaveChangesAsync(ct);

        _testDatabase.Context.CurrencyEntries.AddRange(
            new CashEntry(0, new DateTime(2025, 8, 5, 0, 0, 0, DateTimeKind.Utc), 5000m) { Labels = [salary], UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(0, new DateTime(2025, 8, 6, 0, 0, 0, DateTimeKind.Utc), -100m) { Labels = [], UserId = 1, CurrencyId = DefaultCurrency.USD.Id },
            new CashEntry(0, friday, 6000m) { Labels = [salary], UserId = 1, CurrencyId = DefaultCurrency.PLN.Id },
            new CashEntry(0, saturday, -50m) { Labels = [investment], UserId = 1, CurrencyId = DefaultCurrency.USD.Id });
        _testDatabase.Context.AssetListings.Add(new AssetListing
        {
            Id = 9200,
            AssetId = 1,
            Ticker = "CSPX",
            ExchangeMic = "XNAS",
            ExchangeName = "United States",
            TradingCurrency = "USD",
            PriceMultiplier = 1m,
            IsActive = true
        });
        _testDatabase.Context.InvestmentTransactions.Add(new InvestmentTransaction
        {
            UserId = 1,
            AssetListingId = 9200,
            Type = InvestmentTransactionType.Buy,
            Quantity = 2m,
            UnitPrice = 100m,
            Fee = 0m,
            Currency = "USD",
            TradeDate = DateOnly.FromDateTime(saturday)
        });
        await _testDatabase.Context.SaveChangesAsync(ct);

        _exchange.Setup(x => x.GetExchangeRateAsync(
            It.Is<Currency>(c => c.ShortName == "USD"),
            It.Is<Currency>(c => c.ShortName == "PLN"),
            It.IsAny<DateTime>(),
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync([(new DateTime(2025, 8, 6, 0, 0, 0, DateTimeKind.Utc), 4.00m), (friday, 4.10m)]);

        Authorize("TestUser", 1, UserRole.User);
        var client = new MoneyFlowHttpClient(Client);

        var monthlySavings = await client.GetMonthlySavingsRate(1, DefaultCurrency.PLN, rangeStart, rangeEnd, ct);
        var monthlyInvestments = await client.GetMonthlyInvestmentRate(1, DefaultCurrency.PLN, rangeStart, rangeEnd, ct);

        Assert.Equal(12, monthlySavings.Count);
        Assert.Equal((5000m, 400m, 0m), (monthlySavings[0].Salary, monthlySavings[0].Spending, monthlySavings[0].Invested));
        Assert.Equal((6000m, 0m, 205m), (monthlySavings[^1].Salary, monthlySavings[^1].Spending, monthlySavings[^1].Invested));

        Assert.Equal(12, monthlyInvestments.Count);
        Assert.Equal((5000m, 0m), (monthlyInvestments[0].Salary, monthlyInvestments[0].InvestmentsChange));
        Assert.Equal((6000m, 820m), (monthlyInvestments[^1].Salary, monthlyInvestments[^1].InvestmentsChange));

        var julyStart = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var singleJulySavings = Assert.Single(await client.GetSavingsRate(1, DefaultCurrency.PLN, julyStart, rangeEnd).ToListAsync(ct));
        var singleJulyInvestment = Assert.Single(await client.GetInvestmentRate(1, DefaultCurrency.PLN, julyStart, rangeEnd).ToListAsync(ct));
        Assert.Equal((monthlySavings[^1].Salary, monthlySavings[^1].Spending, monthlySavings[^1].Invested),
            (singleJulySavings.Salary, singleJulySavings.Spending, singleJulySavings.Invested));
        Assert.Equal((monthlyInvestments[^1].Salary, monthlyInvestments[^1].InvestmentsChange),
            (singleJulyInvestment.Salary, singleJulyInvestment.InvestmentsChange));
    }

    [Fact]
    public async Task GetNetWorth_CashAndBondEntries_ReturnAggregatedValue()
    {
        await SeedCashEntries();

        _testDatabase.Context.CurrencyEntries.Add(
            new CashEntry(100, _nowUtc.AddDays(-5), 5000m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        _testDatabase.Context.Bonds.Add(CreateBondDetails(1, _nowUtc));
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        _testDatabase.Context.BondEntries.Add(
            new BondEntry(300, _nowUtc.AddDays(-10), 3000m, 1) { UserId = 1 });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Authorize("TestUser", 1, UserRole.User);

        // Act
        var result = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{_nowUtc:O}", TestContext.Current.CancellationToken);

        // Assert - Should aggregate all account types
        Assert.NotNull(result);

        // Result should be > 0 and include contributions from all accounts
        // Exact value depends on stock price provider mock
        Assert.True(result > 8000m, $"Expected net worth > 8000 (currency + bonds alone), got {result}");
    }

    [Fact]
    public async Task GetNetWorth_LargePortfolio_CountsEveryEntry()
    {

        // Add 500 entries over time
        for (int i = 0; i < 500; i++)
        {
            _testDatabase.Context.CurrencyEntries.Add(
                new CashEntry(i + 1, _nowUtc.AddDays(-500 + i), 100m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        }
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Authorize("TestUser", 1, UserRole.User);

        var result = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{_nowUtc:O}", TestContext.Current.CancellationToken);

        Assert.Equal(50_000m, result);
    }

    [Fact]
    public async Task GetNetWorth_RangeWithMultipleAccountChanges_ReturnsCorrectTimeSeries()
    {
        // Arrange - Account with changing values over time
        // Add entries with varying value changes
        _testDatabase.Context.CurrencyEntries.Add(
            new CashEntry(1, _nowUtc.AddDays(-10), 1000m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        _testDatabase.Context.CurrencyEntries.Add(
            new CashEntry(2, _nowUtc.AddDays(-7), 500m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        _testDatabase.Context.CurrencyEntries.Add(
            new CashEntry(3, _nowUtc.AddDays(-5), -300m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        _testDatabase.Context.CurrencyEntries.Add(
            new CashEntry(4, _nowUtc.AddDays(-2), 200m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });

        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Authorize("TestUser", 1, UserRole.User);

        // Act
        var result = await GetNetWorthRange(_nowUtc.AddDays(-10), _nowUtc);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(11, result.Count); // 11 days from -10 to 0

        // Verify values change over time as expected
        Assert.True(result[_nowUtc.AddDays(-10)] >= 1000m);
        Assert.True(result[_nowUtc.AddDays(-7)] >= 1500m);
        Assert.True(result[_nowUtc.AddDays(-5)] >= 1200m);
        Assert.True(result[_nowUtc.AddDays(-2)] >= 1400m);
        Assert.True(result[_nowUtc] >= 1400m);
    }

    [Fact]
    public async Task GetNetWorth_EmptyPortfolio_ReturnsZero()
    {
        // Arrange - Create user with no accounts
        Authorize("EmptyUser", 999, UserRole.User);

        // Act
        var result = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/999/{DefaultCurrency.USD.Id}/{_nowUtc:O}", TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(0m, result);
    }

    [Fact]
    public async Task GetNetWorth_BoundaryDates_ReturnsCorrectValues()
    {
        // Arrange

        var bondFirstDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _testDatabase.Context.CurrencyEntries.Add(
            new CashEntry(1, bondFirstDate, 1000m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        _testDatabase.Context.CurrencyEntries.Add(
            new CashEntry(2, bondFirstDate.AddYears(1), 500m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });

        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Authorize("TestUser", 1, UserRole.User);

        // Act - Test at earliest entry date
        var firstDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var resultAtFirst = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{firstDate:O}", TestContext.Current.CancellationToken);

        // Act - Test date between entries
        var middleDate = firstDate.AddMonths(6);
        var resultAtMiddle = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{middleDate:O}", TestContext.Current.CancellationToken);

        // Act - Test at latest entry date
        var lastDate = firstDate.AddYears(1);
        var resultAtLast = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{lastDate:O}", TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(resultAtFirst);
        Assert.True(resultAtFirst >= 1000m, $"At first date, expected >= 1000, got {resultAtFirst}");

        Assert.NotNull(resultAtMiddle);
        Assert.True(resultAtMiddle >= 1000m, $"At middle date, expected >= 1000, got {resultAtMiddle}");

        Assert.NotNull(resultAtLast);
        Assert.True(resultAtLast >= 1500m, $"At last date, expected >= 1500, got {resultAtLast}");
    }

    [Fact]
    public async Task GetNetWorth_RangeVersion_MatchesSingleDateResults()
    {
        // Arrange - Currency + Bond + Stock accounts spanning multiple dates
        await SeedCashEntries();

        _testDatabase.Context.Bonds.Add(CreateBondDetails(30, _nowUtc));
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        _testDatabase.Context.BondEntries.Add(new BondEntry(1, _nowUtc.AddDays(-9), 1000m, 30) { UserId = 1 });
        _testDatabase.Context.BondEntries.Add(new BondEntry(2, _nowUtc.AddDays(-4), 500m, 30) { UserId = 1 });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Authorize("TestUser", 1, UserRole.User);

        var rangeStart = _nowUtc.AddDays(-7);
        var rangeEnd = _nowUtc;

        // Act - call range endpoint once and compare against per-day single-date calls
        var rangeResult = await GetNetWorthRange(rangeStart, rangeEnd);

        var expected = new Dictionary<DateTime, decimal?>();
        for (DateTime date = rangeEnd; date >= rangeStart; date = date.AddDays(-1))
            expected[date] = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{date:O}", TestContext.Current.CancellationToken);

        // Assert - same days, same values
        Assert.NotNull(rangeResult);
        Assert.Equal(expected.Count, rangeResult.Count);
        foreach (var (date, singleValue) in expected)
        {
            Assert.True(rangeResult.ContainsKey(date), $"Range result missing date {date:o}");
            Assert.True(singleValue.HasValue, $"Single-date result missing value for {date:o}");
            Assert.Equal(singleValue!.Value, rangeResult[date]);
        }
    }

    [Fact]
    public async Task GetNetWorth_RangeVersion_LargePortfolio_CountsEveryEntryOnItsDay()
    {
        // Arrange - 500 entries over 500 days

        for (int i = 0; i < 500; i++)
        {
            _testDatabase.Context.CurrencyEntries.Add(
                new CashEntry(i + 1, _nowUtc.AddDays(-500 + i), 100m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        }
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Authorize("TestUser", 1, UserRole.User);

        // Act - 365-day range
        var result = await GetNetWorthRange(_nowUtc.AddDays(-365), _nowUtc);

        // Assert - entries exist from 500 days ago until yesterday, 100 each
        Assert.NotNull(result);
        Assert.Equal(366, result.Count);
        Assert.Equal(13_600m, result.MinBy(point => point.Key).Value);
        Assert.Equal(50_000m, result.MaxBy(point => point.Key).Value);
    }

    [Fact]
    public async Task GetNetWorth_MultipleUsersIsolation_ReturnsOnlyUserData()
    {
        // Arrange - Create accounts for two different users

        _testDatabase.Context.CurrencyEntries.Add(new CashEntry(1, _nowUtc, 1000m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        _testDatabase.Context.CurrencyEntries.Add(new CashEntry(2, _nowUtc, 5000m) { UserId = 2, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act - User 1 gets their net worth
        Authorize("User1", 1, UserRole.User);
        var user1Result = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{_nowUtc:O}", TestContext.Current.CancellationToken);

        // Act - User 2 gets their net worth
        Authorize("User2", 2, UserRole.User);
        var user2Result = await Client.GetFromJsonAsync<decimal?>($"api/MoneyFlow/GetNetWorth/2/{DefaultCurrency.PLN.Id}/{_nowUtc:O}", TestContext.Current.CancellationToken);

        // Assert - Each user should only see their own data
        Assert.Equal(1000m, user1Result);
        Assert.Equal(5000m, user2Result);
    }

    public static TheoryData<Func<DateTime, string>> OtherUserMoneyFlowEndpointUrls => new()
    {
        now => $"api/MoneyFlow/GetNetWorth/2/{DefaultCurrency.USD.Id}/{now:O}",
        now => $"api/MoneyFlow/GetNetWorth/2/{DefaultCurrency.USD.Id}/{now.AddDays(-7):O}/{now:O}",
        now => $"api/MoneyFlow/GetInflow/2/{DefaultCurrency.USD.Id}/{now.AddDays(-7):O}/{now:O}",
        now => $"api/MoneyFlow/GetOutflow/2/{DefaultCurrency.USD.Id}/{now.AddDays(-7):O}/{now:O}",
        now => $"api/MoneyFlow/GetNetCashFlow/2/{DefaultCurrency.USD.Id}/{now.AddDays(-7):O}/{now:O}",
        now => $"api/MoneyFlow/GetCapital/2/{DefaultCurrency.USD.Id}/{now.AddDays(-7):O}/{now:O}",
        now => $"api/MoneyFlow/GetClosingBalance/2/{DefaultCurrency.USD.Id}/{now.AddDays(-7):O}/{now:O}",
        now => $"api/MoneyFlow/GetLabelPayments?userId=2&currencyId=0&end={now:O}",
        now => $"api/MoneyFlow/GetLabelsValue?userId=2&start={now.AddDays(-7):O}&end={now:O}",
        now => $"api/MoneyFlow/GetInvestmentRate?userId=2&currencyId={DefaultCurrency.USD.Id}&start={now.AddDays(-7):O}&end={now:O}",
        now => $"api/MoneyFlow/GetMonthlyInvestmentRate?userId=2&currencyId={DefaultCurrency.USD.Id}&start={now.AddDays(-7):O}&end={now:O}",
        now => $"api/MoneyFlow/GetSavingsRate?userId=2&currencyId={DefaultCurrency.PLN.Id}&start={now.AddDays(-7):O}&end={now:O}",
        now => $"api/MoneyFlow/GetMonthlySavingsRate?userId=2&currencyId={DefaultCurrency.PLN.Id}&start={now.AddDays(-7):O}&end={now:O}",
    };

    [Theory]
    [MemberData(nameof(OtherUserMoneyFlowEndpointUrls))]
    public async Task UserScopedEndpoints_ForOtherUser_ReturnForbidden(Func<DateTime, string> endpointUrl)
    {
        Authorize("User1", 1, UserRole.User);

        var response = await Client.GetAsync(endpointUrl(_nowUtc), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Seeds a cash account that books a -500 "Investment" outflow alongside an investment account
    // (Stock-type, new asset model) that holds the matching shares. The holdings value belongs in
    // closing balance, the cash outflow in cash flow — and neither must leak into the other.
    private async Task SeedCashAndInvestments(DateTime day0, bool includeHighPriceSell = false)
    {
        // Cash: +1000 on day0, then the −500 "Investment" outflow on day0+1.
        _testDatabase.Context.CurrencyEntries.Add(new CashEntry(1, day0, 1000m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });
        _testDatabase.Context.CurrencyEntries.Add(new CashEntry(2, day0.AddDays(1), -500m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] });

        // Investment listing priced at 100 USD with quotes across the whole window.
        const long listingId = 9100;
        _testDatabase.Context.AssetListings.Add(new AssetListing
        {
            Id = listingId,
            AssetId = 1,
            Ticker = "CSPX",
            ExchangeMic = "XNAS",
            ExchangeName = "United States",
            TradingCurrency = "USD",
            PriceMultiplier = 1m,
            IsActive = true
        });
        for (int i = 0; i <= 2; i++)
            _testDatabase.Context.PriceQuotes.Add(new PriceQuote
            {
                AssetListingId = listingId,
                Provider = MarketDataProvider.AlphaVantage,
                Price = 100m,
                Currency = "USD",
                PriceTime = new DateTimeOffset(day0.AddDays(i), TimeSpan.Zero),
                QuoteType = PriceQuoteType.EndOfDay,
                FetchedAt = DateTimeOffset.UtcNow
            });

        // Buy 5 units on day0+1 (mirrors the cash outflow), so holdings value = 5 * 100 = 500 USD.
        _testDatabase.Context.InvestmentTransactions.Add(new InvestmentTransaction
        {
            UserId = 1,

            AssetListingId = listingId,
            Type = InvestmentTransactionType.Buy,
            Quantity = 5m,
            UnitPrice = 100m,
            Currency = "USD",
            TradeDate = DateOnly.FromDateTime(day0.AddDays(1))
        });

        if (includeHighPriceSell)
        {
            _testDatabase.Context.InvestmentTransactions.Add(new InvestmentTransaction
            {
                UserId = 1,

                AssetListingId = listingId,
                Type = InvestmentTransactionType.Sell,
                Quantity = 2m,
                UnitPrice = 250m,
                Currency = "USD",
                TradeDate = DateOnly.FromDateTime(day0.AddDays(2))
            });
        }

        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unreadable")]
    public async Task BondRateGap_ReportsMissingNamesInNumericAndSeriesResponses(string? dateValue)
    {
        var purchase = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var asOf = purchase.AddDays(2);
        var healthy = CreateBondDetails(7, purchase, unitValue: 100m);
        var missing = CreateBondDetails(8, purchase, unitValue: 100m);
        missing.Name = "Unavailable bond (PLN)";
        missing.CalculationMethods = dateValue is null
            ? []
            : [new() { Id = 8, DateOperator = DateOperator.UntilDate, DateValue = dateValue, Rate = 0.05m }];
        missing.Currency = healthy.Currency;
        _testDatabase.Context.Bonds.AddRange(healthy, missing);
        _testDatabase.Context.BondEntries.AddRange(
            new BondEntry(1, purchase, 2m, healthy.Id) { UserId = 1 },
            new BondEntry(2, purchase, 5m, missing.Id) { UserId = 1 });
        var ct = TestContext.Current.CancellationToken;
        await _testDatabase.Context.SaveChangesAsync(ct);
        Authorize("TestUser", 1, UserRole.User);
        var expected = BondEntry.GetClosingPrice(DateOnly.FromDateTime(purchase), 2m, DateOnly.FromDateTime(asOf), healthy);
        var client = new MoneyFlowHttpClient(Client);

        using var scalar = await Client.GetAsync($"api/MoneyFlow/GetNetWorth/1/{DefaultCurrency.PLN.Id}/{asOf:O}", ct);
        scalar.EnsureSuccessStatusCode();
        Assert.Equal(Math.Round(expected, 2), await scalar.Content.ReadFromJsonAsync<decimal>(ct));
        Assert.Equal(missing.Name, Uri.UnescapeDataString(Assert.Single(scalar.Headers.GetValues("X-Missing-Bonds"))));

        var netWorth = Assert.Single((await client.GetNetWorthSummary(1, DefaultCurrency.PLN, asOf, asOf)).Series);
        Assert.Equal(Math.Round(expected, 2), netWorth.Value);
        Assert.Equal([missing.Name], netWorth.MissingBonds);
        Assert.False(netWorth.IsPriced);

        var closing = Assert.Single(await client.GetClosingBalance(1, DefaultCurrency.PLN, asOf, asOf));
        Assert.Equal(expected, closing.Value);
        Assert.Equal([missing.Name], closing.MissingBonds);
        Assert.False(closing.IsPriced);
    }

    [Fact]
    public async Task GetClosingBalance_IncludesInvestmentHoldings()
    {
        var day0 = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedCashAndInvestments(day0);
        Authorize("TestUser", 1, UserRole.User);

        _exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "PLN"),
            It.Is<Currency>(c => c.ShortName == "USD"), day0, day0.AddDays(2), It.IsAny<CancellationToken>())).ReturnsAsync([(day0, 0.25m)]);

        var result = await new MoneyFlowHttpClient(Client).GetClosingBalance(1, DefaultCurrency.USD, day0, day0.AddDays(2));

        // 1,000 PLN becomes 250 USD. The next day 500 PLN remains alongside 500 USD of holdings.
        Assert.Equal([250m, 625m, 625m], result.OrderBy(p => p.DateTime).Select(p => p.Value));
    }

    [Fact]
    public async Task NetWorthAndBalances_PoolAccountLinkedAndUnlinkedEntries_PerOwner()
    {
        var day0 = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        _testDatabase.Context.CurrencyEntries.AddRange(
            new CashEntry(1, day0, 1000m) { UserId = 1, CurrencyId = DefaultCurrency.PLN.Id, Labels = [] },
            // Entries without an account still belong to their owner; another owner's entry never counts.
            new CashEntry(2, day0.AddDays(1), 250m) { Labels = [], UserId = 1, CurrencyId = 0 },
            new CashEntry(3, day0.AddDays(1), 9999m) { Labels = [], UserId = 2, CurrencyId = 0 });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Authorize("TestUser", 1, UserRole.User);
        var client = new MoneyFlowHttpClient(Client);

        var netWorth = await GetNetWorthRange(day0, day0.AddDays(2));
        var closing = await client.GetClosingBalance(1, DefaultCurrency.PLN, day0, day0.AddDays(2));
        var net = await client.GetNetCashFlow(1, DefaultCurrency.PLN, day0, day0.AddDays(2));

        Assert.Equal([1000m, 1250m, 1250m], netWorth.OrderBy(x => x.Key).Select(x => x.Value));
        Assert.Equal([1000m, 1250m, 1250m], closing.OrderBy(x => x.DateTime).Select(x => x.Value));
        Assert.Equal(1250m, net.Sum(x => x.Value));
    }

    // #1265: net worth and closing balance must value foreign-currency holdings at the exchange
    // rate, and report the currency as skipped when no rate is available instead of silently dropping it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Summaries_ConvertForeignHoldings_OrSkipUnpricedCurrency(bool exchangeRateAvailable)
    {
        var day0 = new DateTime(2024, 6, 3, 0, 0, 0, DateTimeKind.Utc);
        await SeedCashAndInvestments(day0);
        Authorize("TestUser", 1, UserRole.User);

        List<(DateTime Date, decimal? Value)> rates = exchangeRateAvailable ? [(day0, 4m)] : [];
        _exchange.Setup(x => x.GetExchangeRateAsync(
            It.Is<Currency>(c => c.ShortName == "USD"),
            It.Is<Currency>(c => c.ShortName == "PLN"),
            It.IsAny<DateTime>(),
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(rates);

        var client = new MoneyFlowHttpClient(Client);
        var netWorth = await client.GetNetWorthSummary(1, DefaultCurrency.PLN, day0, day0.AddDays(2));
        var closing = await client.GetClosingBalanceSummary(1, DefaultCurrency.PLN, day0, day0.AddDays(2));

        // day0: cash 1000 PLN only. day0+1: cash drops to 500 PLN, 500 USD of holdings appear.
        if (exchangeRateAvailable)
        {
            // 500 USD * 4 PLN/USD = 2000, lifting the total to 2500 from day0+1.
            Assert.Equal([1000m, 2500m, 2500m], netWorth.Series.OrderBy(x => x.DateTime).Select(x => x.Value));
            Assert.Equal([1000m, 2500m, 2500m], closing.Series.OrderBy(x => x.DateTime).Select(x => x.Value));
            Assert.Empty(netWorth.SkippedCurrencies);
            Assert.Empty(closing.SkippedCurrencies);
        }
        else
        {
            // Without a USD rate the holdings cannot be valued: they drop out and USD is reported skipped.
            Assert.Equal([1000m, 500m, 500m], netWorth.Series.OrderBy(x => x.DateTime).Select(x => x.Value));
            Assert.Equal([1000m, 500m, 500m], closing.Series.OrderBy(x => x.DateTime).Select(x => x.Value));
            Assert.Equal(["USD"], netWorth.SkippedCurrencies);
            Assert.Equal(["USD"], closing.SkippedCurrencies);
        }

        // day0 precedes the buy on day0+1, so a 1-day request needs no conversion and never reports USD.
        var netWorthDay0 = await client.GetNetWorthSummary(1, DefaultCurrency.PLN, day0, day0);
        var closingDay0 = await client.GetClosingBalanceSummary(1, DefaultCurrency.PLN, day0, day0);
        Assert.DoesNotContain("USD", netWorthDay0.SkippedCurrencies);
        Assert.DoesNotContain("USD", closingDay0.SkippedCurrencies);
    }

    [Fact]
    public async Task CashFlow_DoesNotDoubleCountInvestmentHoldings()
    {
        var day0 = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedCashAndInvestments(day0);
        Authorize("TestUser", 1, UserRole.User);

        var client = new MoneyFlowHttpClient(Client);
        var netCashFlow = await client.GetNetCashFlow(1, DefaultCurrency.PLN, day0, day0.AddDays(2));
        var inflow = await client.GetInflow(1, DefaultCurrency.PLN, day0, day0.AddDays(2));
        var outflow = await client.GetOutflow(1, DefaultCurrency.PLN, day0, day0.AddDays(2));

        // Only the cash account contributes: +1000 in, −500 out, net +500. The 500 of investment
        // holdings value must NOT surface as an inflow, or money-flow double counts the cash outflow.
        Assert.Equal(500m, netCashFlow.Sum(x => x.Value));
        Assert.Equal(1000m, inflow.Sum(x => x.Value));
        Assert.Equal(-500m, outflow.Sum(x => x.Value));
        Assert.Equal(-500m, netCashFlow.Single(x => x.DateTime == day0.AddDays(1)).Value);
    }

    [Fact]
    public async Task GetCapital_IncludesInvestmentTrades()
    {
        var day0 = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedCashAndInvestments(day0);
        Authorize("TestUser", 1, UserRole.User);

        var result = await new MoneyFlowHttpClient(Client).GetCapital(
            1,
            DefaultCurrency.USD,
            day0,
            day0.AddDays(2));

        Assert.Equal(0m, result.Single(x => x.DateTime == day0).Value);
        Assert.Equal(500m, result.Single(x => x.DateTime == day0.AddDays(1)).Value);
        Assert.Equal(500m, result.Single(x => x.DateTime == day0.AddDays(2)).Value);
    }

    [Fact]
    public async Task GetCapital_ReconstructsSellFromHistoricalCost_NotSaleProceeds()
    {
        var day0 = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedCashAndInvestments(day0, includeHighPriceSell: true);
        Authorize("TestUser", 1, UserRole.User);

        var result = await new MoneyFlowHttpClient(Client).GetCapital(
            1,
            DefaultCurrency.USD,
            day0,
            day0.AddDays(2));

        Assert.Equal(0m, result.Single(x => x.DateTime == day0).Value);
        Assert.Equal(500m, result.Single(x => x.DateTime == day0.AddDays(1)).Value);
        // The sell is for 2 of the 5 units, so only 2 * 100 of historical cost leaves capital;
        // the 250 sale price must not create a discontinuity in the Capital series.
        Assert.Equal(300m, result.Single(x => x.DateTime == day0.AddDays(2)).Value);
    }

    public override void Dispose()
    {
        base.Dispose();
        if (_testDatabase is null)
            return;

        _testDatabase.Dispose();
        _testDatabase = null!;
        GC.SuppressFinalize(this);
    }
}
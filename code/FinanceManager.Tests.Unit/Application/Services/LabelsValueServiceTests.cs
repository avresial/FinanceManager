using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.MoneyFlow.LabelsValue;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class LabelsValueServiceTests
{
    private static readonly DateTime _start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddDays(10).AddHours(12);
    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new(MockBehavior.Strict);
    private readonly LabelsValueService _service;

    public LabelsValueServiceTests()
    {
        FinancialLabel[] labels = [
            new() { Id = 1, Name = "Rent" },
            new() { Id = 2, Name = "Home" },
            new() { Id = 3, Name = "Food" },
            new() { Id = 4, Name = "Broker", Classifications = [new FinancialLabelClassification
            {
                Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind,
                Value = FinancialLabelClassificationCatalog.InvestmentValue
            }] }
        ];
        var catalog = new Mock<IFinancialLabelsRepository>();
        catalog.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(labels.ToAsyncEnumerable());
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(x => x.GetCurrency(DefaultCurrency.PLN.Id, It.IsAny<CancellationToken>())).ReturnsAsync(DefaultCurrency.PLN);
        currencies.Setup(x => x.GetCurrency(DefaultCurrency.USD.Id, It.IsAny<CancellationToken>())).ReturnsAsync(DefaultCurrency.USD);
        _service = new(_ledger, catalog.Object, currencies.Object, new MoneyFlowRateCache(_exchange.Object),
            NullLogger<LabelsValueService>.Instance);
    }

    [Fact]
    public async Task MonthToDate_OnlySpending_IncludesUnlabelled_ExcludesInvestmentAndIncome()
    {
        _ledger.Add(0, _start.AddTicks(-1), -100)
            .Add(0, _start, -50, [1])
            .Add(0, _start, 1000, [1])
            .Add(1, _start, -80, [4])
            .Add(0, _end, -60)
            .Add(0, _end.AddTicks(1), -200);

        var rows = await _service.GetLabelsValue(-3, DefaultCurrency.PLN, _end, new HashSet<string>(), TestContext.Current.CancellationToken);

        Assert.Equal(["Unlabelled", "Rent"], rows.Select(x => x.Name));
        Assert.Null(rows[0].LabelId);
        Assert.Equal([60m, 50m], rows.Select(x => x.Value));
    }

    [Fact]
    public async Task UnknownCurrency_IsLeftOutInsteadOfFailingTheList()
    {
        _ledger.Add(999, _start, -70, [1]).Add(0, _start, -50, [1]);

        var row = Assert.Single(await _service.GetLabelsValue(1, DefaultCurrency.PLN, _end, new HashSet<string>(), TestContext.Current.CancellationToken));

        Assert.Equal(50m, row.Value);
    }

    [Fact]
    public async Task SplitOnce_ExtraCentsGoToLowestDistinctIds_RegardlessOfInputOrder()
    {
        _ledger.Add(0, _start, -10.01m, [3, 1, 2, 1]).Add(0, _end, -0.01m, [2, 1]);
        var rows = await _service.GetLabelsValue(1, DefaultCurrency.PLN, _end, new HashSet<string>(), TestContext.Current.CancellationToken);
        Assert.Equal([1, 2, 3], rows.Select(x => x.LabelId));
        Assert.Equal([3.35m, 3.34m, 3.33m], rows.Select(x => x.Value));
        Assert.Equal(10.02m, rows.Sum(x => x.Value));
    }

    [Fact]
    public async Task ConvertsBeforeSplitting_UsesOneBoundedSeries_CarriesOnlyPastRates_ReportsSkippedCurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        _ledger.Add(1, _start, -100, [1]).Add(1, _start.AddDays(1), -1.005m, [2, 1])
            .Add(1, _start.AddDays(2), -2).Add(1, _end, -5, [3]);
        _exchange.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, _start.AddDays(-7), _end.Date, ct))
            .ReturnsAsync([(_start.AddDays(1), 3m), (_end.Date, 4m)]);
        HashSet<string> skipped = [];
        var rows = await _service.GetLabelsValue(1, DefaultCurrency.PLN, _end, skipped, ct);
        Assert.Equal(["USD"], skipped);
        Assert.Equal([20m, 6m, 1.51m, 1.51m], rows.Select(x => x.Value));
        Assert.Single(_exchange.Invocations);
    }

    [Fact]
    public async Task CancelledRequest_StopsBeforeReading()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _service.GetLabelsValue(1, DefaultCurrency.PLN, _end, new HashSet<string>(), new CancellationToken(true)));
    }
}
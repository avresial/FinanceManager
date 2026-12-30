using FinanceManager.Application.MoneyFlow.Spending;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class CurrencyExpenseDistributionServiceTests
{
    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly CurrencyExpenseDistributionService _service;
    private readonly DateTime _date = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
    private readonly FinancialLabel _essential = CreateLabel(1, "Rent", FinancialLabelClassificationCatalog.EssentialValue);
    private readonly FinancialLabel _want = CreateLabel(2, "Dining", FinancialLabelClassificationCatalog.WantValue);

    public CurrencyExpenseDistributionServiceTests()
    {
        Mock<IFinancialLabelsRepository> labels = new();
        labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(new[] { _essential, _want }.ToAsyncEnumerable());
        _service = new CurrencyExpenseDistributionService(_ledger, labels.Object);
    }

    [Fact]
    public async Task GetExpenseDistribution_SumsOutflowsPerClassification_IgnoringInflowsAndUnlabelled()
    {
        _ledger.Add(0, _date, -100m, [_essential.Id])
            .Add(0, _date, -20.456m, [_want.Id])
            .Add(0, _date, -10m, [_want.Id])
            .Add(0, _date, 500m, [_essential.Id])
            .Add(0, _date, -999m, []);

        var result = await _service.GetExpenseDistribution(1, DefaultCurrency.PLN, _date, _date, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Count);
        Assert.Equal(100m, result.Single(r => r.Name == FinancialLabelClassificationCatalog.EssentialValue).Value);
        Assert.Equal(30.46m, result.Single(r => r.Name == FinancialLabelClassificationCatalog.WantValue).Value);
    }

    [Fact]
    public async Task GetExpenseDistribution_GuestOwnerUnlinkedEntries_AreIncluded()
    {
        _ledger.Add(0, _date, -40m, [_essential.Id]);

        var result = await _service.GetExpenseDistribution(-7, DefaultCurrency.PLN, _date, _date, TestContext.Current.CancellationToken);

        Assert.Equal(40m, Assert.Single(result).Value);
    }

    [Fact]
    public async Task GetExpenseDistribution_UnresolvedClassification_IsSkipped()
    {
        _ledger.Add(0, _date, -10m, [_essential.Id, _want.Id]);

        Assert.Empty(await _service.GetExpenseDistribution(1, DefaultCurrency.PLN, _date, _date, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetExpenseDistribution_ResolvesEachRepeatedSingleLabelOncePerRead(bool classified)
    {
        var classifications = _essential.Classifications;
        if (!classified)
            classifications.Clear();

        Mock<ICollection<FinancialLabelClassification>> tracked = new();
        tracked.Setup(x => x.GetEnumerator()).Returns(() => classifications.GetEnumerator());
        _essential.Classifications = tracked.Object;
        _ledger.Add(0, _date, -1.23m, [_essential.Id])
            .Add(1, _date, -2.34m, [_essential.Id]);

        var first = await _service.GetExpenseDistribution(1, DefaultCurrency.PLN, _date, _date, TestContext.Current.CancellationToken);

        if (classified)
            Assert.Equal(3.57m, Assert.Single(first).Value);
        else
            Assert.Empty(first);

        tracked.Verify(x => x.GetEnumerator(), Times.Once);

        classifications = _want.Classifications;
        var refreshed = Assert.Single(await _service.GetExpenseDistribution(1, DefaultCurrency.PLN, _date, _date, TestContext.Current.CancellationToken));
        Assert.Equal(FinancialLabelClassificationCatalog.WantValue, refreshed.Name);
        Assert.Equal(3.57m, refreshed.Value);
        tracked.Verify(x => x.GetEnumerator(), Times.Exactly(2));
    }

    [Fact]
    public async Task GetExpenseDistribution_MixedLabels_PreservesVotesAndSkipsMissingLabels()
    {
        _want.Classifications.Add(new FinancialLabelClassification
        {
            Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind,
            Value = FinancialLabelClassificationCatalog.UnknownValue
        });
        const int missingLabelId = 999;
        _ledger.Add(0, _date, -50m, [_want.Id])
            .Add(0, _date, -51m, [missingLabelId])
            .Add(0, _date, -52m, [missingLabelId])
            .Add(0, _date, -0.07m, [_essential.Id, missingLabelId])
            .Add(0, _date, -12.345m, [_essential.Id, _essential.Id, _want.Id]);

        var result = Assert.Single(await _service.GetExpenseDistribution(1, DefaultCurrency.PLN, _date, _date, TestContext.Current.CancellationToken));

        Assert.Equal(FinancialLabelClassificationCatalog.EssentialValue, result.Name);
        Assert.Equal(12.42m, result.Value);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task GetExpenseDistribution_CancellationAfterFirstClassificationPrecedesNextEntry(bool classified, bool unlabeled)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var classifications = _essential.Classifications;
        if (!classified)
            classifications.Clear();

        Mock<ICollection<FinancialLabelClassification>> tracked = new();
        tracked.Setup(x => x.GetEnumerator()).Returns(() =>
        {
            cancellation.Cancel();
            return classifications.GetEnumerator();
        });
        _essential.Classifications = tracked.Object;

        Mock<IReadOnlyList<int>> nextLabels = new();
        nextLabels.SetupGet(x => x.Count).Returns(unlabeled ? 0 : 1);
        nextLabels.SetupGet(x => x[0]).Returns(_essential.Id);
        _ledger.Add(0, _date, -1.23m, [_essential.Id])
            .Add(0, _date, -2.34m, nextLabels.Object);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _service.GetExpenseDistribution(1, DefaultCurrency.PLN, _date, _date, cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        tracked.Verify(x => x.GetEnumerator(), Times.Once);
        nextLabels.VerifyNoOtherCalls();
    }

    private static FinancialLabel CreateLabel(int id, string name, string value) =>
        new()
        {
            Id = id,
            Name = name,
            Classifications = [new FinancialLabelClassification { Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = value }]
        };
}
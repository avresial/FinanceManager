using FinanceManager.Api.Features.Dashboard.Controllers;
using FinanceManager.Api.Features.Dashboard.Models;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Security.Claims;

namespace FinanceManager.Tests.Unit.Api.Features.Dashboard.Controllers;

[Collection("Api")]
[Trait("Category", "Unit")]
public class TransactionLogControllerRangeChangeTests
{
    private const int _userId = 1;
    private static readonly DateTime _day = new(2026, 10, 20);
    private readonly Mock<ITransactionLogService> _service = new(MockBehavior.Strict);
    private readonly TransactionLogController _controller;

    public TransactionLogControllerRangeChangeTests()
    {
        _controller = new TransactionLogController(_service.Object, new InvestmentTransactionPriceRecoveryService(
            Mock.Of<IInvestmentTransactionRepository>(), Mock.Of<IInvestmentPriceProvider>(), Mock.Of<ICacheInvalidator>(),
            NullLogger<InvestmentTransactionPriceRecoveryService>.Instance), Mock.Of<ITransactionTopMoversService>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, _userId.ToString())], "mock"))
                }
            }
        };
    }

    [Fact]
    public async Task PassesTheNormalisedFilters_AndMapsEachLineToTheWireContract()
    {
        var ct = TestContext.Current.CancellationToken;
        _service.Setup(s => s.GetRangeChange(_userId, It.Is<TransactionLogQuery>(q => q.Start == _day.AddDays(-30) && q.End == _day
                && q.Kinds!.SequenceEqual(new[] { TransactionKind.Cash, TransactionKind.Bond }) && q.Currencies!.SequenceEqual(new[] { "USD" })
                && q.Search == "rent" && q.Cursor == null), ct))
            .ReturnsAsync([new(TransactionKind.Cash, "USD", -12.5m, 3), new(TransactionKind.Bond, null, 4m, 1), new(TransactionKind.Investment, "USD", -5m, 2, UnpricedCount: 1)]);

        var result = await _controller.RangeChange(_userId, new TransactionLogFilterQuery
        {
            Start = _day.AddDays(-30),
            End = _day,
            Kinds = [TransactionKind.Cash, TransactionKind.Bond],
            Currencies = [" usd "],
            Search = "rent"
        }, ct);

        var lines = Assert.IsType<List<TransactionRangeChangeDto>>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal([
            new(TransactionKindDto.Cash, "USD", -12.5m, 3),
            new(TransactionKindDto.Bond, null, 4m, 1),
            new(TransactionKindDto.Investment, "USD", -5m, 2, UnpricedCount: 1),
        ], lines);
    }

    [Fact]
    public async Task ItemsPageAndRangeChange_BuildTheSameNormalizedFilterQuery()
    {
        var ct = TestContext.Current.CancellationToken;
        var filter = new TransactionLogFilterQuery
        {
            Start = _day.AddDays(-14),
            End = _day,
            Kinds = [TransactionKind.Investment, TransactionKind.Dividend],
            Currencies = [" eur ", "USD", "EUR"],
            Search = "s&p",
            Direction = TransactionFlow.Out,
            Labels = [" Groceries ", "Rent", "GROCERIES"]
        };
        TransactionLogQuery? pageQuery = null;
        TransactionLogQuery? rangeQuery = null;
        _service.Setup(s => s.GetItemsPage(_userId, It.IsAny<TransactionLogQuery>(), ct))
            .Callback<int, TransactionLogQuery, CancellationToken>((_, q, _) => pageQuery = q)
            .ReturnsAsync(new TransactionLogItemsPage([], null));
        _service.Setup(s => s.GetRangeChange(_userId, It.IsAny<TransactionLogQuery>(), ct))
            .Callback<int, TransactionLogQuery, CancellationToken>((_, q, _) => rangeQuery = q)
            .ReturnsAsync([]);

        await _controller.ItemsPage(_userId, filter, cancellationToken: ct);
        await _controller.RangeChange(_userId, filter, ct);

        Assert.NotNull(pageQuery);
        Assert.NotNull(rangeQuery);
        Assert.Equal((pageQuery.Start, pageQuery.End, pageQuery.Search, pageQuery.Direction),
            (rangeQuery.Start, rangeQuery.End, rangeQuery.Search, rangeQuery.Direction));
        Assert.Equal(TransactionFlow.Out, rangeQuery.Direction);
        Assert.Equal(pageQuery.Kinds, rangeQuery.Kinds);
        Assert.Equal(pageQuery.Currencies, rangeQuery.Currencies);
        Assert.Equal(["Groceries", "Rent"], rangeQuery.Labels);
        Assert.Equal(pageQuery.Labels, rangeQuery.Labels);
    }

    [Fact]
    public async Task ForbidsOtherUsers_AndRejectsInvalidQueries_WithoutReading()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.IsType<ForbidResult>(await _controller.RangeChange(_userId + 1, new TransactionLogFilterQuery { Start = _day, End = _day }, ct));
        var invalid = await _controller.RangeChange(_userId, new TransactionLogFilterQuery
        {
            Start = _day,
            End = _day.AddDays(-1),
            Currencies = ["EURO"],
            Direction = (TransactionFlow)7,
            Labels = [" "]
        }, ct);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(invalid);
        Assert.Equal(StatusCodes.Status400BadRequest, objectResult.StatusCode);
        var problem = Assert.IsAssignableFrom<ValidationProblemDetails>(objectResult.Value);
        Assert.Contains("start", problem.Errors.Keys);
        Assert.Contains("currencies", problem.Errors.Keys);
        Assert.Contains("direction", problem.Errors.Keys);
        Assert.Contains("labels", problem.Errors.Keys);
        _service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(100, 200, StatusCodes.Status200OK)]
    [InlineData(101, 5, StatusCodes.Status400BadRequest)]
    [InlineData(1, 201, StatusCodes.Status400BadRequest)]
    public async Task LimitsTheNumberAndLengthOfLabels(int count, int length, int expectedStatus)
    {
        var ct = TestContext.Current.CancellationToken;
        if (expectedStatus == StatusCodes.Status200OK)
            _service.Setup(s => s.GetRangeChange(_userId, It.IsAny<TransactionLogQuery>(), ct)).ReturnsAsync([]);

        var result = await _controller.RangeChange(_userId, new TransactionLogFilterQuery
        {
            Start = _day.AddDays(-1),
            End = _day,
            Labels = [.. Enumerable.Range(0, count).Select(i => (i.ToString() + new string('x', length)).Substring(0, length))]
        }, ct);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(expectedStatus, objectResult.StatusCode);
        if (expectedStatus == StatusCodes.Status400BadRequest)
            Assert.Contains("labels", Assert.IsAssignableFrom<ValidationProblemDetails>(objectResult.Value).Errors.Keys);
        _service.VerifyAll();
    }
}
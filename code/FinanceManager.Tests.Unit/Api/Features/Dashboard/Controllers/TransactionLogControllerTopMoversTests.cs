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
public class TransactionLogControllerTopMoversTests
{
    private const int _userId = 1;
    private static readonly DateTime _day = new(2026, 10, 20);
    private readonly Mock<ITransactionTopMoversService> _service = new(MockBehavior.Strict);
    private readonly TransactionLogController _controller;

    public TransactionLogControllerTopMoversTests()
    {
        _controller = new TransactionLogController(Mock.Of<ITransactionLogService>(), new InvestmentTransactionPriceRecoveryService(
            Mock.Of<IInvestmentTransactionRepository>(), Mock.Of<IInvestmentPriceProvider>(), Mock.Of<ICacheInvalidator>(),
            NullLogger<InvestmentTransactionPriceRecoveryService>.Instance), _service.Object)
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
    public async Task PassesTheNormalisedFilters_AndMapsTheMoversToTheWireContract()
    {
        var ct = TestContext.Current.CancellationToken;
        _service.Setup(s => s.GetTopMovers(_userId, It.Is<TransactionLogQuery>(q => q.Start == _day.AddDays(-30) && q.End == _day
                && q.Kinds!.SequenceEqual(new[] { TransactionKind.Cash, TransactionKind.Bond }) && q.Currencies!.SequenceEqual(new[] { "USD" })
                && q.Search == "rent" && q.Direction == TransactionFlow.Out && q.Labels!.SequenceEqual(new[] { "Home" }) && q.Cursor == null), ct))
            .ReturnsAsync(new TransactionTopMovers("PLN",
                [new(TransactionKind.Bond, 4, _day, "EDO1235", null, 3m, null)],
                [new(TransactionKind.Cash, 3, _day.AddDays(-1), "Rent", "Home", -90m, "USD")],
                ["EUR"], UnpricedTrades: 1));

        var result = await _controller.TopMovers(_userId, new TransactionLogFilterQuery
        {
            Start = _day.AddDays(-30),
            End = _day,
            Kinds = [TransactionKind.Cash, TransactionKind.Bond],
            Currencies = [" usd "],
            Search = "rent",
            Direction = TransactionFlow.Out,
            Labels = [" Home "],
        }, ct);

        var movers = Assert.IsType<TransactionTopMoversDto>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal("PLN", movers.Currency);
        Assert.Equal([new TransactionMoverDto(TransactionKindDto.Bond, 4, _day, "EDO1235", null, 3m, null)], movers.Inflows);
        Assert.Equal([new TransactionMoverDto(TransactionKindDto.Cash, 3, _day.AddDays(-1), "Rent", "Home", -90m, "USD")], movers.Outflows);
        Assert.Equal(["EUR"], movers.UnrankedCurrencies);
        Assert.Equal(1, movers.UnpricedTrades);
    }

    [Fact]
    public async Task ForbidsOtherUsers_AndRejectsInvalidQueries_WithoutReading()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.IsType<ForbidResult>(await _controller.TopMovers(_userId + 1, new TransactionLogFilterQuery { Start = _day, End = _day }, ct));
        var invalid = await _controller.TopMovers(_userId, new TransactionLogFilterQuery
        {
            Start = _day,
            End = _day.AddDays(-1),
            Kinds = [(TransactionKind)42],
            Currencies = [.. Enumerable.Repeat("USD", 101)],
            Labels = [.. Enumerable.Repeat("x", TransactionLogQuery.MaxLabels + 1)],
        }, ct);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(invalid);
        Assert.Equal(StatusCodes.Status400BadRequest, objectResult.StatusCode);
        var problem = Assert.IsAssignableFrom<ValidationProblemDetails>(objectResult.Value);
        Assert.Contains("start", problem.Errors.Keys);
        Assert.Contains("kinds", problem.Errors.Keys);
        Assert.Contains("currencies", problem.Errors.Keys);
        Assert.Contains("labels", problem.Errors.Keys);
        _service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, _userId)]
    [InlineData("invalid", _userId)]
    [InlineData("0", 0)]
    public async Task ForbidsACallerWithoutAValidOwnerId(string? claim, int routeId)
    {
        Claim[] claims = claim is null ? [] : [new(ClaimTypes.NameIdentifier, claim)];
        _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "mock"));

        Assert.IsType<ForbidResult>(await _controller.TopMovers(routeId, new TransactionLogFilterQuery { Start = _day, End = _day }, TestContext.Current.CancellationToken));
        _service.VerifyNoOtherCalls();
    }
}
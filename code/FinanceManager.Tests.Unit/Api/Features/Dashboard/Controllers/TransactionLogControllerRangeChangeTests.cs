using FinanceManager.Api.Features.Dashboard.Controllers;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Repositories;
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
            NullLogger<InvestmentTransactionPriceRecoveryService>.Instance))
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
            .ReturnsAsync([new(TransactionKind.Cash, "USD", -12.5m, 3), new(TransactionKind.Bond, null, 4m, 1)]);

        var result = await _controller.RangeChange(_userId, _day.AddDays(-30), _day, [TransactionKind.Cash, TransactionKind.Bond], [" usd "], "rent", ct);

        var lines = Assert.IsType<List<TransactionRangeChangeDto>>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal([new(TransactionKindDto.Cash, "USD", -12.5m, 3), new(TransactionKindDto.Bond, null, 4m, 1)], lines);
    }

    [Fact]
    public async Task ForbidsOtherUsers_AndRejectsInvalidQueries_WithoutReading()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.IsType<ForbidResult>(await _controller.RangeChange(_userId + 1, _day, _day, cancellationToken: ct));
        var invalid = await _controller.RangeChange(_userId, _day, _day.AddDays(-1), currencies: ["EURO"], cancellationToken: ct);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(invalid);
        Assert.Equal(StatusCodes.Status400BadRequest, objectResult.StatusCode);
        var problem = Assert.IsAssignableFrom<ValidationProblemDetails>(objectResult.Value);
        Assert.Contains("start", problem.Errors.Keys);
        Assert.Contains("currencies", problem.Errors.Keys);
        _service.VerifyNoOtherCalls();
    }
}
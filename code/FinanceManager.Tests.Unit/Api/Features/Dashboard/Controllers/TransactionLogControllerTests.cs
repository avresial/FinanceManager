using FinanceManager.Api.Features.Dashboard.Controllers;
using FinanceManager.Api.Features.Dashboard.Models;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Security.Claims;

namespace FinanceManager.Tests.Unit.Api.Features.Dashboard.Controllers;

[Collection("Api")]
[Trait("Category", "Unit")]
public class TransactionLogControllerTests
{
    private const int _testUserId = 1;

    private readonly Mock<ITransactionLogService> _transactionLogService = new();
    private readonly Mock<IInvestmentPriceProvider> _priceProvider = new();
    private readonly TransactionLogController _controller;

    public TransactionLogControllerTests()
    {
        _controller = new TransactionLogController(_transactionLogService.Object, new InvestmentTransactionPriceRecoveryService(
            Mock.Of<IInvestmentTransactionRepository>(), _priceProvider.Object, Mock.Of<ICacheInvalidator>(),
            NullLogger<InvestmentTransactionPriceRecoveryService>.Instance), Mock.Of<ITransactionTopMoversService>());

        var user = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, _testUserId.ToString())], "mock"));
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = user }
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Exists_ForTheOwner_ReturnsTheServiceAnswer(bool hasAny)
    {
        _transactionLogService.Setup(x => x.HasAny(_testUserId, TestContext.Current.CancellationToken)).ReturnsAsync(hasAny);

        var result = await _controller.Exists(_testUserId, TestContext.Current.CancellationToken);

        Assert.Equal(hasAny, Assert.IsType<OkObjectResult>(result).Value);
    }

    [Fact]
    public async Task Exists_ForAnotherUser_IsForbiddenWithoutReading()
    {
        var result = await _controller.Exists(_testUserId + 1, TestContext.Current.CancellationToken);

        Assert.IsType<ForbidResult>(result);
        _transactionLogService.Verify(x => x.HasAny(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Page_PassesSearchAlongsideExistingFilters()
    {
        var day = new DateTime(2026, 10, 20);
        var query = new TransactionLogQuery(day, day, Kinds: [TransactionKind.Cash], Currencies: ["USD"], Search: "Café & bond");
        var page = new TransactionLogItemsPage([], null);
        _transactionLogService.Setup(x => x.GetItemsPage(_testUserId, It.Is<TransactionLogQuery>(q =>
            q.Search == query.Search && q.Kinds!.Contains(TransactionKind.Cash) && q.Currencies!.Contains("USD")),
            TestContext.Current.CancellationToken)).ReturnsAsync(page);
        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery { Start = day, End = day, Kinds = [TransactionKind.Cash], Currencies = ["usd"], Search = query.Search },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.IsType<TransactionLogItemsPageDto>(Assert.IsType<OkObjectResult>(result).Value);
        _transactionLogService.VerifyAll();
    }

    [Fact]
    public async Task ItemsPage_MapsEachItemKindAndTheCursor_ToTheWireContract()
    {
        var day = new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);
        var cursor = new TransactionLogCursor(day, TransactionKind.Bond, 2);
        _transactionLogService.Setup(x => x.GetItemsPage(_testUserId, It.Is<TransactionLogQuery>(q => q.Search == "x" && q.PageSize == 3),
            TestContext.Current.CancellationToken)).ReturnsAsync(new TransactionLogItemsPage(
        [
            new CurrencyTransactionLogItem(new(1, day, -10, "Lunch", 3, "EUR", null, [])),
            new BondTransactionLogItem(new(2, day, 5, "Bond", 7, "USD", null, [])),
            new InvestmentTransactionLogItem(new InvestmentTransaction
            {
                EntryId = 3, TradeDate = DateOnly.FromDateTime(day), Quantity = 1, UnitPrice = 2, Currency = "USD"
            }),
        ], cursor));

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery { Start = day, End = day, Search = "x" }, pageSize: 3,
            cancellationToken: TestContext.Current.CancellationToken);

        var page = Assert.IsType<TransactionLogItemsPageDto>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(new TransactionLogCursorDto(day, TransactionKindDto.Bond, 2), page.NextCursor);
        var cash = Assert.IsType<CurrencyTransactionLogItemDto>(page.Items[0]);
        Assert.Equal((3, "EUR", 1L, "Lunch"), (cash.CurrencyId, cash.Currency, cash.EntryId, cash.Description));
        Assert.Equal(7, Assert.IsType<BondTransactionLogItemDto>(page.Items[1]).BondDetailsId);
        Assert.Equal(3L, Assert.IsType<InvestmentTransactionLogItemDto>(page.Items[2]).Transaction.Id);
        // The trade already has a price, so recovery must not ask the provider for one.
        _priceProvider.Verify(x => x.GetPriceInTargetCurrencyAsync(It.IsAny<long>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ItemsPage_ForbidsOtherUsers_AndRejectsInvalidQueries()
    {
        var day = new DateTime(2026, 10, 20);

        Assert.IsType<ForbidResult>(await _controller.ItemsPage(_testUserId + 1, new TransactionLogFilterQuery { Start = day, End = day }, cancellationToken: TestContext.Current.CancellationToken));
        var invalid = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery { Start = day, End = day.AddDays(-1) }, pageSize: 0, cursorEntryId: 1,
            cancellationToken: TestContext.Current.CancellationToken);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(invalid);
        Assert.Equal(StatusCodes.Status400BadRequest, objectResult.StatusCode);
        var problem = Assert.IsAssignableFrom<ValidationProblemDetails>(objectResult.Value);
        Assert.Contains("pageSize", problem.Errors.Keys);
        Assert.Contains("start", problem.Errors.Keys);
        Assert.Contains("cursorDate", problem.Errors.Keys);
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Get_ReturnsOk_ForAuthenticatedUser()
    {
        // Arrange
        List<TransactionLogEntryDto> transactions =
        [
            new(TransactionKind.Cash, 1, new DateTime(2024, 3, 5), -50, "Groceries"),
        ];
        _transactionLogService.Setup(s => s.GetLastTransactions(_testUserId, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(transactions);

        // Act
        var result = await _controller.Get(_testUserId, 10, TestContext.Current.CancellationToken);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Same(transactions, okResult.Value);
    }

    [Fact]
    public async Task Get_ReturnsForbid_WhenRequestingAnotherUsersData()
    {
        // Act
        var result = await _controller.Get(_testUserId + 1, 10, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<ForbidResult>(result);
        _transactionLogService.Verify(s => s.GetLastTransactions(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Page_ForOwner_PassesRangeCursorAndCancellation()
    {
        var day = new DateTime(2024, 3, 5);
        var cursor = new TransactionLogCursor(day, TransactionKind.Bond, 12);
        // The Transactions page endpoint always asks for the running totals its rows show.
        var query = new TransactionLogQuery(day.AddDays(-1), day, 2, cursor) { IncludeRunningTotals = true };
        var page = new TransactionLogItemsPage([], null);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, query, TestContext.Current.CancellationToken)).ReturnsAsync(page);

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery { Start = query.Start, End = query.End }, 2,
            cursor.Date, cursor.Kind, cursor.EntryId, cancellationToken: TestContext.Current.CancellationToken);

        Assert.IsType<TransactionLogItemsPageDto>(Assert.IsType<OkObjectResult>(result).Value);
        _transactionLogService.VerifyAll();
    }

    [Fact]
    public async Task Page_WithFilters_PassesKindsAndCurrenciesToTheQuery()
    {
        var day = new DateTime(2024, 3, 5);
        var page = new TransactionLogItemsPage([], null);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, It.Is<TransactionLogQuery>(q =>
                q.Kinds!.SequenceEqual(new[] { TransactionKind.Bond, TransactionKind.Investment }) &&
                q.Currencies!.SequenceEqual(new[] { "USD", "EUR" })), TestContext.Current.CancellationToken))
            .ReturnsAsync(page);

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Kinds = [TransactionKind.Bond, TransactionKind.Investment],
            Currencies = ["usd", " EUR ", "USD"]
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.IsType<TransactionLogItemsPageDto>(Assert.IsType<OkObjectResult>(result).Value);
        _transactionLogService.VerifyAll();
    }

    [Fact]
    public async Task Page_WithLabels_PassesTrimmedNamesDeduplicatedCaseInsensitively()
    {
        var day = new DateTime(2024, 3, 5);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, It.Is<TransactionLogQuery>(q =>
                q.Labels!.SequenceEqual(new[] { "Groceries", "Rent" }) && q.Search == "shop"), TestContext.Current.CancellationToken))
            .ReturnsAsync(new TransactionLogItemsPage([], null));

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Search = "shop",
            Labels = [" Groceries ", "Rent", "GROCERIES"]
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.IsType<OkObjectResult>(result);
        _transactionLogService.VerifyAll();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Page_WithBlankLabel_ReturnsValidationProblem(string? label)
    {
        var day = new DateTime(2024, 3, 5);

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Labels = ["Rent", label!]
        }, cancellationToken: TestContext.Current.CancellationToken);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(400, objectResult.StatusCode);
        Assert.Contains("labels", Assert.IsAssignableFrom<ValidationProblemDetails>(objectResult.Value).Errors.Keys);
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(100, 200, 200)]
    [InlineData(101, 5, 400)]
    [InlineData(1, 201, 400)]
    public async Task Page_LimitsTheNumberAndLengthOfLabels(int count, int length, int expectedStatus)
    {
        var day = new DateTime(2024, 3, 5);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, It.IsAny<TransactionLogQuery>(), TestContext.Current.CancellationToken))
            .ReturnsAsync(new TransactionLogItemsPage([], null));

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Labels = [.. Enumerable.Range(0, count).Select(i => (i.ToString() + new string('x', length)).Substring(0, length))]
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode);
    }

    [Fact]
    public async Task Page_WithoutFilters_PassesNoFilterToTheQuery()
    {
        var day = new DateTime(2024, 3, 5);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, It.Is<TransactionLogQuery>(q =>
                q.Kinds == null && q.Currencies == null && q.Labels == null), TestContext.Current.CancellationToken))
            .ReturnsAsync(new TransactionLogItemsPage([], null));

        await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery { Start = day.AddDays(-1), End = day }, cancellationToken: TestContext.Current.CancellationToken);

        _transactionLogService.VerifyAll();
    }

    [Fact]
    public async Task Page_WithMaximumNumberOfCurrencies_IsAccepted()
    {
        var day = new DateTime(2024, 3, 5);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, It.IsAny<TransactionLogQuery>(), TestContext.Current.CancellationToken))
            .ReturnsAsync(new TransactionLogItemsPage([], null));

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Currencies = [.. Enumerable.Repeat("USD", 100)]
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.IsType<OkObjectResult>(result);
    }

    [Theory]
    [InlineData(TransactionFlow.In)]
    [InlineData(TransactionFlow.Out)]
    public async Task Page_WithDirection_PassesItToTheQuery(TransactionFlow direction)
    {
        var day = new DateTime(2024, 3, 5);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, It.Is<TransactionLogQuery>(q =>
                q.Direction == direction && q.Kinds!.SequenceEqual(new[] { TransactionKind.Cash })), TestContext.Current.CancellationToken))
            .ReturnsAsync(new TransactionLogItemsPage([], null));

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Kinds = [TransactionKind.Cash],
            Direction = direction
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.IsType<OkObjectResult>(result);
        _transactionLogService.VerifyAll();
    }

    [Fact]
    public async Task Page_WithoutDirection_PassesNoDirection()
    {
        var day = new DateTime(2024, 3, 5);
        _transactionLogService.Setup(s => s.GetItemsPage(_testUserId, It.Is<TransactionLogQuery>(q => q.Direction == null),
                TestContext.Current.CancellationToken))
            .ReturnsAsync(new TransactionLogItemsPage([], null));

        await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery { Start = day.AddDays(-1), End = day }, cancellationToken: TestContext.Current.CancellationToken);

        _transactionLogService.VerifyAll();
    }

    [Fact]
    public async Task Page_WithUndefinedDirection_ReturnsValidationProblem()
    {
        var day = new DateTime(2024, 3, 5);

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Direction = (TransactionFlow)7
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(400, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Page_WithUndefinedTransactionKind_ReturnsValidationProblem()
    {
        var day = new DateTime(2024, 3, 5);

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Kinds = [TransactionKind.Cash, (TransactionKind)99]
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(400, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task Page_WithMalformedCurrencyCode_ReturnsValidationProblem(int code)
    {
        var day = new DateTime(2024, 3, 5);

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Currencies = ["USD", code.ToString()]
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(400, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Page_WithTooManyCurrencies_ReturnsValidationProblem()
    {
        var day = new DateTime(2024, 3, 5);

        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery
        {
            Start = day.AddDays(-1),
            End = day,
            Currencies = [.. Enumerable.Repeat("USD", 101)]
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(400, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Currencies_ReturnsTheOwnersCurrencies()
    {
        _transactionLogService.Setup(x => x.GetCurrencies(_testUserId, TestContext.Current.CancellationToken)).ReturnsAsync(["PLN", "USD"]);

        var result = await _controller.Currencies(_testUserId, TestContext.Current.CancellationToken);

        Assert.Equal(["PLN", "USD"], Assert.IsType<List<string>>(Assert.IsType<OkObjectResult>(result).Value));
    }

    [Fact]
    public async Task Labels_ReturnsTheOwnersLabelNames()
    {
        _transactionLogService.Setup(x => x.GetLabelNames(_testUserId, TestContext.Current.CancellationToken)).ReturnsAsync(["Groceries", "Rent"]);

        var result = await _controller.Labels(_testUserId, TestContext.Current.CancellationToken);

        Assert.Equal(["Groceries", "Rent"], Assert.IsType<List<string>>(Assert.IsType<OkObjectResult>(result).Value));
    }

    [Fact]
    public async Task Labels_ForOtherUser_IsForbiddenWithoutCallingTheService()
    {
        var result = await _controller.Labels(_testUserId + 1, TestContext.Current.CancellationToken);

        Assert.IsType<ForbidResult>(result);
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Currencies_ForOtherUser_DoesNotCallService()
    {
        Assert.IsType<ForbidResult>(await _controller.Currencies(_testUserId + 1, TestContext.Current.CancellationToken));
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Page_ForOtherUser_DoesNotCallService()
    {
        Assert.IsType<ForbidResult>(await _controller.ItemsPage(_testUserId + 1, new TransactionLogFilterQuery { Start = DateTime.MinValue, End = DateTime.MaxValue }, cancellationToken: TestContext.Current.CancellationToken));
        _transactionLogService.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0, false, false, false, false)]
    [InlineData(101, false, false, false, false)]
    [InlineData(25, true, false, false, false)]
    [InlineData(25, false, true, false, false)]
    [InlineData(25, false, false, true, false)]
    [InlineData(25, false, false, false, true)]
    public async Task Page_InvalidQuery_ReturnsValidationProblem(int size, bool reversed, bool date, bool type, bool id)
    {
        var day = new DateTime(2024, 3, 5);
        var result = await _controller.ItemsPage(_testUserId, new TransactionLogFilterQuery { Start = day, End = reversed ? day.AddDays(-1) : day }, size,
            date ? day : null, type ? TransactionKind.Cash : null, id ? 1 : null, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(400, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        _transactionLogService.VerifyNoOtherCalls();
    }
}
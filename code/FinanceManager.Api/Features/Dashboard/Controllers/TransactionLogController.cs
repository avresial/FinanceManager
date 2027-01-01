using FinanceManager.Api.Features.Dashboard.Extensions;
using FinanceManager.Api.Features.Dashboard.Models;
using FinanceManager.Application.Dashboard;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;

namespace FinanceManager.Api.Features.Dashboard.Controllers;

[Authorize]
[Route("api/[controller]")]
[ApiController]
[Tags("Financial Analysis")]
public class TransactionLogController(ITransactionLogService transactionLogService,
    InvestmentTransactionPriceRecoveryService priceRecoveryService, ITransactionTopMoversService topMoversService) : ControllerBase
{
    private const int _maxCurrencies = 100;
    private const int _maxLabels = TransactionLogQuery.MaxLabels;
    private const int _maxLabelLength = 200;
    private const int _maxDailyValuesYears = 100;

    /// <summary>Whether the user has recorded any cash, bond, investment or dividend transaction.</summary>
    [HttpGet("Exists/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Exists(int userId, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();

        return Ok(await transactionLogService.HasAny(ownerId, cancellationToken));
    }

    [HttpGet("Currencies/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Currencies(int userId, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();

        return Ok(await transactionLogService.GetCurrencies(ownerId, cancellationToken));
    }

    /// <summary>The label names in use on the user's own cash, bond and trade entries, for the label filter options.</summary>
    [HttpGet("Labels/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Labels(int userId, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();

        return Ok(await transactionLogService.GetLabelNames(ownerId, cancellationToken));
    }

    /// <summary>
    /// One page of the user's typed transactions, newest first, optionally narrowed by kind, currency, text,
    /// direction (<c>In</c> or <c>Out</c>; see <see cref="TransactionFlow"/>) and labels. Repeated <c>labels</c>
    /// keep the entries carrying any of those label names (case-insensitive); <c>search</c> also matches label names.
    /// Missing unit prices of the investment trades on the page are recovered and saved before the page is returned,
    /// unless <paramref name="recoverPrices"/> is false: recovery can wait for an external price provider.
    /// </summary>
    [HttpGet("ItemsPage/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(TransactionLogItemsPageDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ItemsPage(int userId,
        [FromQuery] TransactionLogFilterQuery filter,
        [FromQuery] int pageSize = 25, [FromQuery] DateTime? cursorDate = null,
        [FromQuery] TransactionKind? cursorKind = null, [FromQuery] long? cursorEntryId = null,
        [FromQuery] bool recoverPrices = true, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (BuildQuery(filter, pageSize, cursorDate, cursorKind, cursorEntryId) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        // The rows show the balance after each cash entry and the position after each bond entry, so this endpoint asks for them.
        var page = await transactionLogService.GetItemsPage(ownerId, query with { IncludeRunningTotals = true }, cancellationToken);
        // Bounded by the page size; already-priced trades are skipped, so paging back over recovered rows makes no provider calls.
        List<InvestmentTransaction> trades = [.. page.Items.OfType<InvestmentTransactionLogItem>().Select(item => item.Transaction)];
        if (recoverPrices && trades.Count > 0)
            await priceRecoveryService.RecoverMissingPricesAsync(trades, ownerId, cancellationToken);
        return Ok(page.ToDto());
    }

    /// <summary>
    /// The net change of the whole range for the same kind, currency, search, direction and label filters as <see cref="ItemsPage"/>: cash per currency,
    /// bonds in units, trades by cash impact per trade currency and dividends by cash received per payout currency.
    /// An empty list means nothing matched.
    /// </summary>
    [HttpGet("RangeChange/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TransactionRangeChangeDto>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RangeChange(int userId,
        [FromQuery] TransactionLogFilterQuery filter,
        CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (BuildQuery(filter) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        var lines = await transactionLogService.GetRangeChange(ownerId, query, cancellationToken);
        return Ok(lines.Select(line => new TransactionRangeChangeDto((TransactionKindDto)line.Kind, line.Currency, line.Net, line.Count, line.UnpricedCount)).ToList());
    }

    /// <summary>
    /// The UTC days, ascending, with at least one transaction in the range for the same filters as <see cref="ItemsPage"/>,
    /// so a date picker can mark them.
    /// </summary>
    [HttpGet("Days/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<DateOnly>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Days(int userId,
        [FromQuery] TransactionLogFilterQuery filter,
        CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (BuildQuery(filter) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        return Ok(await transactionLogService.GetDays(ownerId, query, cancellationToken));
    }

    /// <summary>Cash balances per visible currency at the range end, plus one closing balance series for a single currency.</summary>
    [HttpGet("CashBalance/{userId:int}")]
    [ProducesResponseType<TransactionCashBalanceDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> CashBalance(int userId, [FromQuery] TransactionLogFilterQuery filter,
        [FromServices] TransactionCashBalanceService cashBalance, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (BuildQuery(filter) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        return Ok(await cashBalance.GetAsync(ownerId, query, cancellationToken));
    }

    /// <summary>
    /// The value hero for exactly one kind, Bond or Investment: the positions held in the range per visible currency natively,
    /// each currency with its own value series with capital (and the user's benchmark for investments).
    /// It replaced <c>HoldingsValue</c>, whose response had one flat series, so an installed app from before the change fails instead of misreading it.
    /// </summary>
    [HttpGet("HoldingsValueByCurrency/{userId:int}")]
    [ProducesResponseType<TransactionHoldingsValueDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> HoldingsValueByCurrency(int userId, [FromQuery] TransactionLogFilterQuery filter,
        [FromServices] TransactionHoldingsValueService holdingsValue, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (filter.Kinds is not [TransactionKind.Bond or TransactionKind.Investment])
            ModelState.AddModelError("kinds", "Select exactly one kind: Bond or Investment.");
        if (BuildQuery(filter) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        return Ok(await holdingsValue.GetAsync(ownerId, query.Kinds![0], query, cancellationToken));
    }

    /// <summary>
    /// Daily cash, cash owed, bond and investment values of the selected kinds (all when none is given; dividends count as investments)
    /// and the end of the day before the range. One currency keeps its original amounts; several are converted to the owner's settings
    /// currency at each day's rate. Search, direction and labels are validated but never change a balance.
    /// </summary>
    [HttpGet("DailyValues/{userId:int}")]
    [ProducesResponseType<TransactionDailyValuesDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> DailyValues(int userId, [FromQuery] TransactionLogFilterQuery filter,
        [FromServices] TransactionDailyValuesService dailyValues, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        // Every day is valued, so an open-ended range has to be refused rather than calculated.
        if (filter.End.Year - filter.Start.Year > _maxDailyValuesYears)
            ModelState.AddModelError("start", $"The range can cover at most {_maxDailyValuesYears} years.");
        if (BuildQuery(filter) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        return Ok(await dailyValues.GetAsync(ownerId, query, cancellationToken));
    }

    /// <summary>
    /// The five largest inflows and outflows of the whole range for the same filters as <see cref="ItemsPage"/>, in native amounts (bonds in
    /// units). They are ranked by value in the owner's settings currency at one rate per currency, the latest on or before the range end;
    /// currencies without a rate are listed in <c>unrankedCurrencies</c> and trades without a price counted in <c>unpricedTrades</c>.
    /// Both are excluded from the ranking.
    /// </summary>
    [HttpGet("TopMovers/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(TransactionTopMoversDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> TopMovers(int userId,
        [FromQuery] TransactionLogFilterQuery filter,
        CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (BuildQuery(filter) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        var movers = await topMoversService.GetTopMovers(ownerId, query, cancellationToken);
        return Ok(new TransactionTopMoversDto(movers.Currency, [.. movers.Inflows.Select(ToDto)], [.. movers.Outflows.Select(ToDto)],
            [.. movers.UnrankedCurrencies],
            movers.UnpricedTrades));
    }

    private static TransactionMoverDto ToDto(TransactionMover mover) =>
        new((TransactionKindDto)mover.Kind, mover.EntryId, mover.Date, mover.Title, mover.Detail, mover.Amount, mover.Currency);

    // Records every problem in ModelState and returns null when the query is invalid.
    private TransactionLogQuery? BuildQuery(TransactionLogFilterQuery filter, int pageSize = 25,
        DateTime? cursorDate = null, TransactionKind? cursorKind = null, long? cursorEntryId = null)
    {
        if (pageSize is < 1 or > 100)
            ModelState.AddModelError(nameof(pageSize), "Page size must be between 1 and 100.");
        if (TransactionLogQuery.AsUtc(filter.Start) > TransactionLogQuery.AsUtc(filter.End))
            ModelState.AddModelError("start", "Start must be on or before end.");
        var hasCursor = cursorDate.HasValue || cursorKind.HasValue || cursorEntryId.HasValue;
        if (hasCursor && !(cursorDate.HasValue && cursorKind.HasValue && cursorEntryId.HasValue))
            ModelState.AddModelError(nameof(cursorDate), "Supply all cursor fields together.");
        if (cursorKind is TransactionKind type && !Enum.IsDefined(type))
            ModelState.AddModelError(nameof(cursorKind), "Unsupported transaction kind.");
        if (cursorEntryId is <= 0)
            ModelState.AddModelError(nameof(cursorEntryId), "Cursor entry ID must be positive.");
        if (filter.Kinds is not null && filter.Kinds.Any(t => !Enum.IsDefined(t)))
            ModelState.AddModelError("kinds", "Unsupported transaction kind.");
        if (filter.Currencies is { Length: > _maxCurrencies })
            ModelState.AddModelError("currencies", $"At most {_maxCurrencies} currencies are allowed.");
        if (filter.Currencies is not null && filter.Currencies.Any(code => code?.Trim() is not { Length: 3 } trimmed || !trimmed.All(char.IsAsciiLetter)))
            ModelState.AddModelError("currencies", "Currency codes must contain three ASCII letters.");
        if (filter.Direction is TransactionFlow direction && !Enum.IsDefined(direction))
            ModelState.AddModelError("direction", "Direction must be In or Out.");
        if (filter.Labels is { Length: > _maxLabels })
            ModelState.AddModelError("labels", $"At most {_maxLabels} labels are allowed.");
        if (filter.Labels is not null && filter.Labels.Any(name => name?.Trim() is not { Length: > 0 and <= _maxLabelLength }))
            ModelState.AddModelError("labels", $"Label names must have 1 to {_maxLabelLength} characters.");
        if (!ModelState.IsValid)
            return null;

        var cursor = hasCursor ? new TransactionLogCursor(cursorDate!.Value, cursorKind!.Value, cursorEntryId!.Value) : null;
        return new TransactionLogQuery(filter.Start, filter.End, pageSize, cursor, filter.Kinds,
            filter.Currencies?.Select(code => code.Trim().ToUpperInvariant()).Distinct().ToArray(), filter.Search, filter.Direction,
            filter.Labels?.Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
using FinanceManager.Api.Features.Dashboard.Extensions;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;

namespace FinanceManager.Api.Features.Dashboard.Controllers;

[Authorize]
[Route("api/[controller]")]
[ApiController]
[Tags("Financial Analysis")]
public class TransactionLogController(ITransactionLogService transactionLogService,
    InvestmentTransactionPriceRecoveryService priceRecoveryService) : ControllerBase
{
    private const int _maxCurrencies = 100;

    /// <summary>
    /// Returns the user's most recent cash, bond, investment and dividend transactions
    /// as compact summaries, ordered newest first.
    /// </summary>
    [HttpGet("Get/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TransactionLogEntryDto>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Get(int userId, [FromQuery, Range(1, 100)] int count = 10, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();

        return Ok(await transactionLogService.GetLastTransactions(ownerId, count, cancellationToken));
    }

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

    /// <summary>
    /// One page of the user's typed transactions, newest first. Missing unit prices of the investment trades
    /// on the page are recovered and saved before the page is returned.
    /// </summary>
    [HttpGet("ItemsPage/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(TransactionLogItemsPageDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ItemsPage(int userId,
        [FromQuery, BindRequired] DateTime start, [FromQuery, BindRequired] DateTime end,
        [FromQuery] int pageSize = 25, [FromQuery] DateTime? cursorDate = null,
        [FromQuery] TransactionKind? cursorKind = null, [FromQuery] long? cursorEntryId = null,
        [FromQuery] TransactionKind[]? kinds = null, [FromQuery] string[]? currencies = null,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (BuildQuery(start, end, pageSize, cursorDate, cursorKind, cursorEntryId, kinds, currencies, search) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        // The Transactions page shows each cash row's balance and each bond row's position, so this endpoint asks for them.
        var page = await transactionLogService.GetItemsPage(ownerId, query with { IncludeRunningTotals = true }, cancellationToken);
        // Bounded by the page size; already-priced trades are skipped, so paging back over recovered rows makes no provider calls.
        List<InvestmentTransaction> trades = [.. page.Items.OfType<InvestmentTransactionLogItem>().Select(item => item.Transaction)];
        if (trades.Count > 0)
            await priceRecoveryService.RecoverMissingPricesAsync(trades, ownerId, cancellationToken);
        return Ok(page.ToDto());
    }

    /// <summary>
    /// The net change of the whole range for the same kind, currency and search filters as <see cref="ItemsPage"/>: cash per currency,
    /// bonds in units, trades by cash impact per trade currency and dividends by cash received per payout currency.
    /// An empty list means nothing matched.
    /// </summary>
    [HttpGet("RangeChange/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TransactionRangeChangeDto>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RangeChange(int userId,
        [FromQuery, BindRequired] DateTime start, [FromQuery, BindRequired] DateTime end,
        [FromQuery] TransactionKind[]? kinds = null, [FromQuery] string[]? currencies = null, [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) || ownerId == 0 || ownerId != userId)
            return Forbid();
        if (BuildQuery(start, end, 25, null, null, null, kinds, currencies, search) is not TransactionLogQuery query)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        var lines = await transactionLogService.GetRangeChange(ownerId, query, cancellationToken);
        return Ok(lines.Select(line => new TransactionRangeChangeDto((TransactionKindDto)line.Kind, line.Currency, line.Net, line.Count)).ToList());
    }

    // Records every problem in ModelState and returns null when the query is invalid.
    private TransactionLogQuery? BuildQuery(DateTime start, DateTime end, int pageSize, DateTime? cursorDate,
        TransactionKind? cursorKind, long? cursorEntryId, TransactionKind[]? kinds, string[]? currencies, string? search)
    {
        if (pageSize is < 1 or > 100)
            ModelState.AddModelError(nameof(pageSize), "Page size must be between 1 and 100.");
        if (TransactionLogQuery.AsUtc(start) > TransactionLogQuery.AsUtc(end))
            ModelState.AddModelError(nameof(start), "Start must be on or before end.");
        var hasCursor = cursorDate.HasValue || cursorKind.HasValue || cursorEntryId.HasValue;
        if (hasCursor && !(cursorDate.HasValue && cursorKind.HasValue && cursorEntryId.HasValue))
            ModelState.AddModelError(nameof(cursorDate), "Supply all cursor fields together.");
        if (cursorKind is TransactionKind type && !Enum.IsDefined(type))
            ModelState.AddModelError(nameof(cursorKind), "Unsupported transaction kind.");
        if (cursorEntryId is <= 0)
            ModelState.AddModelError(nameof(cursorEntryId), "Cursor entry ID must be positive.");
        if (kinds is not null && kinds.Any(t => !Enum.IsDefined(t)))
            ModelState.AddModelError(nameof(kinds), "Unsupported transaction kind.");
        if (currencies is { Length: > _maxCurrencies })
            ModelState.AddModelError(nameof(currencies), $"At most {_maxCurrencies} currencies are allowed.");
        if (currencies is not null && currencies.Any(code => code?.Trim() is not { Length: 3 } trimmed || !trimmed.All(char.IsAsciiLetter)))
            ModelState.AddModelError(nameof(currencies), "Currency codes must contain three ASCII letters.");
        if (!ModelState.IsValid)
            return null;

        var cursor = hasCursor ? new TransactionLogCursor(cursorDate!.Value, cursorKind!.Value, cursorEntryId!.Value) : null;
        return new TransactionLogQuery(start, end, pageSize, cursor, kinds, currencies?.Select(code => code.Trim().ToUpperInvariant()).Distinct().ToArray(), search);
    }
}
using FinanceManager.Api.Features.Transactions.Investments.Services;
using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Transactions.Investments.Controllers;

[Authorize]
[ApiController]
[Route(RequestBodySizeLimits.OwnerInvestmentImportPath)]
[Tags("Owner Investment Trades")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class OwnerInvestmentImportController(InvestmentImportJobs jobs, IGuestSessionAccessor guestSession) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(RequestBodySizeLimits.ImportEndpointBytes)]
    [ProducesResponseType<InvestmentImportJobStatus>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public IActionResult Start(IReadOnlyList<InvestmentTradeImportRow> rows)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var owner)) return Forbid();
        if (rows.Count == 0 || rows.Any(row => row is null || row.RowNumber < 2)
            || rows.Select(row => row.RowNumber).Distinct().Count() != rows.Count)
            return BadRequest("Supply at least one trade with unique CSV row numbers starting at 2.");

        return jobs.Start(owner, guestSession.GuestUserId, rows, out var id) switch
        {
            InvestmentImportJobs.StartOutcome.Queued =>
                AcceptedAtAction(nameof(GetStatus), new { id }, jobs.GetStatus(owner, id)),
            InvestmentImportJobs.StartOutcome.OwnerBusy => OwnerBusy(),
            _ => QueueFull()
        };
    }

    [HttpGet("jobs/{id:guid}")]
    [ProducesResponseType<InvestmentImportJobStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult GetStatus(Guid id)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var owner)) return Forbid();
        return jobs.GetStatus(owner, id) is InvestmentImportJobStatus status ? Ok(status) : NotFound("Import job not found.");
    }

    [HttpPost("jobs/{id:guid}/resolve")]
    [ProducesResponseType<InvestmentImportJobStatus>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Resolve(Guid id, IReadOnlyList<int> acceptedRows)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var owner)) return Forbid();

        return jobs.Resolve(owner, id, acceptedRows.ToHashSet()) switch
        {
            InvestmentImportJobs.ResolutionOutcome.Queued =>
                AcceptedAtAction(nameof(GetStatus), new { id }, jobs.GetStatus(owner, id)),
            InvestmentImportJobs.ResolutionOutcome.NotFound => NotFound("Import job not found."),
            InvestmentImportJobs.ResolutionOutcome.NoPendingConflicts => Conflict("The job has no conflicts awaiting review."),
            InvestmentImportJobs.ResolutionOutcome.OwnerBusy => OwnerBusy(),
            InvestmentImportJobs.ResolutionOutcome.InvalidSelection => BadRequest("Select only rows from the job's pending conflicts."),
            _ => QueueFull()
        };
    }

    private ConflictObjectResult OwnerBusy() => Conflict("You already have an investment import in progress. Wait for it to finish.");

    private ObjectResult QueueFull() => StatusCode(StatusCodes.Status503ServiceUnavailable, "The import queue is full. Try again shortly.");
}
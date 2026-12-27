using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Assets.Controllers;

/// <summary>Fetches missing prices again in the background. There is one run at a time for all administrators.</summary>
[Route("api/admin/assets/prices/missing-fetch")]
[Authorize(Roles = "Admin")]
[ApiController]
[Tags("Admin - Assets")]
public sealed class MissingPriceFetchController(MissingPriceFetchJob job) : ControllerBase
{
    /// <summary>Starts a run for the missing days of a group of listings at one source.</summary>
    [HttpPost]
    [RequestSizeLimit(262_144)]
    [ProducesResponseType<MissingPriceFetchStatus>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Start(MissingPriceFetchRequest request, CancellationToken ct)
    {
        var start = await job.StartAsync(request, ct);
        if (start.Status is not null) return Accepted(start.Status);
        return start.IsBusy
            ? Conflict(new { reason = "fetch-running", message = start.Refusal })
            : BadRequest(start.Refusal);
    }

    /// <summary>The running or last finished run; 204 when none was started since the server started.</summary>
    [HttpGet]
    [ProducesResponseType<MissingPriceFetchStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IActionResult GetStatus() => job.Current is MissingPriceFetchStatus status ? Ok(status) : NoContent();

    /// <summary>Stops the run and answers with its last status. Prices saved so far stay. A finished run is left as it is.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType<MissingPriceFetchStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Stop(Guid id, CancellationToken ct) =>
        await job.StopAsync(id, ct) is MissingPriceFetchStatus status ? Ok(status) : NotFound();
}
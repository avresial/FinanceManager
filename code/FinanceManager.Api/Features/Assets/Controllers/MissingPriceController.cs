using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;

namespace FinanceManager.Api.Features.Assets.Controllers;

[Route("api/admin/assets/prices/missing/{month}")]
[Authorize(Roles = "Admin")]
[ApiController]
[Tags("Admin - Assets")]
public sealed class MissingPriceController(MissingPriceService prices) : ControllerBase
{
    /// <summary>Lists missing prices for past weekdays in one month (yyyy-MM), grouped by cause.</summary>
    [HttpGet]
    [ProducesResponseType<MissingPriceMonth>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MissingPriceMonth>> GetMonth(string month, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (!TryParseMonth(month, today, out var start)) return BadRequest("Use yyyy-MM for the current or a past month.");
        return Ok(await prices.ReadMonth(start, today, ct));
    }

    /// <summary>Sets or undoes exchange closures and acceptance of earlier prices for one month (yyyy-MM).</summary>
    [HttpPut("decisions")]
    [RequestSizeLimit(1_048_576)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SaveDecisions(string month, MissingPriceDecisions request, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (!TryParseMonth(month, today, out var start)) return BadRequest("Use yyyy-MM for the current or a past month.");

        try
        {
            var error = await prices.SaveDecisions(start, today, request, ct);
            return error is null ? NoContent() : BadRequest(error);
        }
        catch (AssetChangeRefusedException exception) { return this.ChangeRefused(exception); }
    }

    private static bool TryParseMonth(string value, DateOnly today, out DateOnly month) =>
        DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out month)
        && month <= today;
}
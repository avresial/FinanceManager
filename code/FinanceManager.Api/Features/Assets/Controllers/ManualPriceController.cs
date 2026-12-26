using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Assets.Controllers;

/// <summary>Manual prices of listings. On its day a manual price counts above every market price until it is removed.</summary>
[Route("api/admin/assets")]
[Authorize(Roles = "Admin")]
[ApiController]
[Tags("Admin - Assets")]
public class ManualPriceController(ManualPriceService manualPrices) : ControllerBase
{
    [HttpPost("listings/{listingId:long}/prices/manual")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddManualPrice(long listingId, [FromBody] ManualPriceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var day = DateOnly.FromDateTime(request.Date.UtcDateTime);
            var result = await manualPrices.SaveAsync([new(listingId, day, request.Price)], cancellationToken);
            return result.Refused.SingleOrDefault() switch
            {
                null => Ok(),
                { Reason: ManualPriceRefusal.UnknownListing } refused => NotFound(refused.Message),
                var refused => BadRequest(refused.Message)
            };
        }
        catch (AssetChangeRefusedException ex) { return this.ChangeRefused(ex); }
    }

    /// <summary>Saves many manual prices at once.</summary>
    /// <remarks>
    /// Rows without a problem are saved even when others are refused; each refused row is returned with its position in the
    /// request and a reason. Duplicate listing/day pairs are checked only among rows without another problem.
    /// An unreadable request or one with more than 10,000 rows is refused (400). Two competing inserts of a new manual price
    /// for the same listing and day can return 409. If the manual price already exists, the later save replaces it.
    /// </remarks>
    [HttpPost("prices/manual")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ManualPricesResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddManualPrices([FromBody] ManualPricesRequest request, CancellationToken cancellationToken)
    {
        if (request.Prices.Count > ManualPricesRequest.MaxRows)
            return BadRequest($"Send at most {ManualPricesRequest.MaxRows} prices in one request.");
        if (request.Prices.Any(row => row is null))
            return BadRequest("A price is empty.");

        try
        {
            return Ok(await manualPrices.SaveAsync(request.Prices, cancellationToken));
        }
        catch (AssetChangeRefusedException ex) { return this.ChangeRefused(ex); }
    }

    /// <summary>Removes the manual price of a day (yyyy-MM-dd). A market price saved for that day counts again.</summary>
    [HttpDelete("listings/{listingId:long}/prices/manual/{day}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveManualPrice(long listingId, DateOnly day, CancellationToken cancellationToken)
    {
        try
        {
            return await manualPrices.RemoveAsync(listingId, day, cancellationToken) ? NoContent() : NotFound();
        }
        catch (AssetChangeRefusedException ex) { return this.ChangeRefused(ex); }
    }
}
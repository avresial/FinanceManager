using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Assets.Controllers;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/assets/incomplete")]
public class IncompleteAssetsController(IncompleteAssetQueueService service) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IncompleteAssetPage>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Get([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, CancellationToken ct = default)
    {
        try { return Ok(await service.GetAsync(page, pageSize, search, ct)); }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }

    [HttpPost("listings/{listingId:long}/symbols")]
    [ProducesResponseType<MarketDataSymbolDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    // replaceSymbolId, when given, is another source on this listing that is disabled atomically once the new one is saved.
    public async Task<IActionResult> SaveSymbol(long listingId, [FromBody] MarketDataSymbolDto symbol, [FromQuery] long? replaceSymbolId, CancellationToken ct)
    {
        try { return Ok(await service.ValidateAndSaveSymbolAsync(listingId, symbol, replaceSymbolId, ct)); }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
        catch (KeyNotFoundException ex) { return NotFound(ex.Message); }
        catch (AssetChangeRefusedException ex) { return this.ChangeRefused(ex); }
    }
}
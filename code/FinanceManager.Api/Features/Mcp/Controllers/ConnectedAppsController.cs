using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Mcp.Controllers;

[ApiController]
[Authorize]
[Route("api/connected-apps")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ConnectedAppsController(McpConnections connections) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)
            ? Ok(await connections.ListAsync(ownerId, ct))
            : Unauthorized();

    [HttpDelete("{id}")]
    public async Task<IActionResult> Disconnect(string id, CancellationToken ct)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Unauthorized();
        return await connections.DisconnectAsync(ownerId, id, ct) ? NoContent() : NotFound();
    }
}
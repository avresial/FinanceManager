using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.MoneyFlow.Controllers;

[Authorize]
[Route("api/[controller]")]
[ApiController]
[Tags("Financial Analysis")]
public class WealthHistoryController(IWealthHistoryService wealthHistoryService) : ControllerBase
{
    /// <summary>Whether the user has ever had an asset and ever had a liability. HasAssets and HasLiabilities answer for today only.</summary>
    [HttpGet("{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WealthHistory))]
    public async Task<IActionResult> Get(int userId, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await wealthHistoryService.GetWealthHistory(userId, cancellationToken)) : Forbid();
}
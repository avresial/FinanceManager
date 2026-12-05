using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.MoneyFlow.Controllers;

[Authorize]
[Route("api/[controller]")]
[ApiController]
[Tags("Financial Analysis")]
public class LiabilitiesController(ILiabilitiesService liabilitiesService) : ControllerBase
{
    [HttpGet("HasLiabilities/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    public async Task<IActionResult> HasLiabilities(int userId, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await liabilitiesService.HasLiabilities(userId)) : Forbid();

    [HttpGet("GetEndLiabilitiesPerPosition/{userId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NameValueResult>))]
    public async Task<IActionResult> GetEndLiabilitiesPerPosition(int userId, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await liabilitiesService.GetEndLiabilitiesPerPosition(userId, start, end).ToListAsync(cancellationToken)) : Forbid();

    [HttpGet("GetEndLiabilitiesPerType/{userId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NameValueResult>))]
    public async Task<IActionResult> GetEndLiabilitiesPerType(int userId, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await liabilitiesService.GetEndLiabilitiesPerType(userId, start, end).ToListAsync(cancellationToken)) : Forbid();

    [HttpGet("GetLiabilitiesTimeSeries/{userId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetLiabilitiesTimeSeries(int userId, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await liabilitiesService.GetLiabilitiesTimeSeries(userId, start, end).ToListAsync(cancellationToken)) : Forbid();

}
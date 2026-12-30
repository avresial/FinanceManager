using FinanceManager.Domain.Administration.Users;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Charting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Administration.Controllers;

[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
[ApiController]
[Tags("Administration")]
public class AdministrationUsersController(IAdministrationUsersService administrationUsersService) : ControllerBase
{

    [HttpGet(nameof(GetNewUsersDaily))]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ChartEntryModel>))]
    public async Task<IActionResult> GetNewUsersDaily() =>
        Ok(await administrationUsersService.GetNewUsersDaily().ToListAsync());


    [HttpGet(nameof(GetDailyActiveUsers))]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ChartEntryModel>))]
    public async Task<IActionResult> GetDailyActiveUsers() =>
        Ok(await administrationUsersService.GetDailyActiveUsers().ToListAsync());

    [HttpGet(nameof(GetTrackedMoneySummary))]
    [ProducesResponseType<TrackedMoneySummary>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTrackedMoneySummary(CancellationToken cancellationToken) =>
        Ok(await administrationUsersService.GetTrackedMoneySummary(cancellationToken));

    [HttpGet(nameof(GetTotalTrackedMoney))]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(decimal))]
    public async Task<IActionResult> GetTotalTrackedMoney(CancellationToken cancellationToken) =>
        Ok(await administrationUsersService.GetTotalTrackedMoney(cancellationToken));

    [HttpGet(nameof(GetUsersCount))]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(int))]
    public async Task<IActionResult> GetUsersCount() =>
        Ok(await administrationUsersService.GetUsersCount());

    [HttpGet("GetUsers/{recordIndex:int}/{recordsCount:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<UserDetails>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetUsers(int recordIndex, int recordsCount)
    {
        if (recordIndex < 0 || recordsCount <= 0) return BadRequest("Invalid pagination parameters");
        var result = administrationUsersService.GetUsers(recordIndex, recordsCount);
        return Ok(await result.ToListAsync());
    }
}
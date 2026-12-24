using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;

namespace FinanceManager.Api.Features.Transactions.Bonds.Controllers;

[Route("api/[controller]")]
[ApiController]
[Tags("Bond Details")]
public class BondDetailsController(IBondDetailsRepository bondDetailsRepository, IBondService bondService) : ControllerBase
{
    [HttpGet("{id:int}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BondDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(int id, CancellationToken cancellationToken)
    {
        var bond = await bondDetailsRepository.GetByIdAsync(id, cancellationToken);
        if (bond is null) return NotFound();

        return Ok(bond);
    }

    [HttpGet]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<BondDetails>))]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken) =>
     Ok(await bondDetailsRepository.GetAllAsync(cancellationToken).ToListAsync(cancellationToken: cancellationToken));

    [HttpGet("by-issuer/{issuer}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<BondDetails>))]
    public async Task<IActionResult> GetByIssuer(string issuer, CancellationToken cancellationToken) =>
     Ok(await bondDetailsRepository.GetByIssuerAsync(issuer, cancellationToken));

    [HttpGet("issuers")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public async Task<IActionResult> GetIssuers(CancellationToken cancellationToken) =>
     Ok(await bondDetailsRepository.GetIssuersAsync(cancellationToken));

    [HttpPost]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Add([FromBody] BondDetails bond, CancellationToken cancellationToken)
    {
        if (bond.CalculationMethods.Count == 0) return BadRequest("A bond needs at least one rate.");
        if (bond.CalculationMethods.Select(FindProblem).FirstOrDefault(problem => problem is not null) is string problem) return BadRequest(problem);
        if (bond.CalculationMethods.DistinctBy(method => method.GetLastDay()).Count() != bond.CalculationMethods.Count)
            return BadRequest("Two rates cannot end on the same day.");

        var id = await bondDetailsRepository.AddAsync(bond, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id }, bond);
    }

    [HttpPut]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BondDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Update([FromBody] UpdateBondDetails updateBondDetails, CancellationToken cancellationToken) =>
        // Saving writes the rates too, so a rate that is changed at the same time must not be written over.
        ChangeBond(null, () => bondDetailsRepository.InOneStepAsync(async () =>
        {
            var bond = await bondDetailsRepository.GetByIdAsync(updateBondDetails.Id, cancellationToken);
            if (bond is null) return null;

            bond.Name = updateBondDetails.NameToUpdate;
            bond.Issuer = updateBondDetails.IssuerToUpdate;
            bond.UnitValue = updateBondDetails.UnitValueToUpdate;

            return await bondDetailsRepository.UpdateAsync(bond, cancellationToken) ? bond : null;
        }, cancellationToken));

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        try
        {
            return await bondService.DeleteAsync(id, cancellationToken) ? NoContent() : NotFound();
        }
        catch (BondChangeRefusedException ex)
        {
            return Conflict(ex.Message);
        }
    }

    [HttpPost("{bondDetailsId:int}/calculation-methods")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BondDetails))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> AddCalculationMethod(int bondDetailsId, [FromBody] BondCalculationMethod calculationMethod, CancellationToken cancellationToken) =>
        ChangeBond(FindProblem(calculationMethod), () => bondService.AddCalculationMethodAsync(bondDetailsId, calculationMethod, cancellationToken));

    [HttpPut("{bondDetailsId:int}/calculation-methods/{calculationMethodId:int}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BondDetails))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> UpdateCalculationMethod(int bondDetailsId, int calculationMethodId, [FromBody] BondCalculationMethod calculationMethod, CancellationToken cancellationToken) =>
        ChangeBond(FindProblem(calculationMethod), () => bondService.UpdateCalculationMethodAsync(bondDetailsId, calculationMethodId, calculationMethod, cancellationToken));

    [HttpDelete("{bondDetailsId:int}/calculation-methods/{calculationMethodId:int}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BondDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> RemoveCalculationMethod(int bondDetailsId, int calculationMethodId, CancellationToken cancellationToken) =>
        ChangeBond(null, () => bondService.RemoveCalculationMethodAsync(bondDetailsId, calculationMethodId, cancellationToken));

    // The answer is the bond as it is stored, so the page never has to guess what it is now.
    private async Task<IActionResult> ChangeBond(string? problem, Func<Task<BondDetails?>> change)
    {
        if (problem is not null) return BadRequest(problem);

        try
        {
            return await change() is BondDetails bond ? Ok(bond) : NotFound();
        }
        catch (BondChangeRefusedException ex)
        {
            return Conflict(ex.Message);
        }
    }

    private static string? FindProblem(BondCalculationMethod method)
    {
        if (!Enum.IsDefined(method.DateOperator)) return "Unsupported calculation method date operator.";
        return DateOnly.TryParseExact(method.DateValue, BondCalculationMethod.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? null : $"The last day of a rate must be written as {BondCalculationMethod.DateFormat}.";
    }
}
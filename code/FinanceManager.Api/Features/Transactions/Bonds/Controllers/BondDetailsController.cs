using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Transactions.Bonds.Controllers;

[Route("api/[controller]")]
[ApiController]
[Tags("Bond Details")]
public class BondDetailsController(IBondDetailsRepository bondDetailsRepository, IBondService bondService) : ControllerBase
{
    private const string _unsupportedDateOperator = "Unsupported calculation method date operator.";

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
        if (bond.CalculationMethods.Any(method => !Enum.IsDefined(method.DateOperator)))
            return BadRequest(_unsupportedDateOperator);

        var id = await bondDetailsRepository.AddAsync(bond, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id }, bond);
    }

    [HttpPut]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update([FromBody] UpdateBondDetails updateBondDetails, CancellationToken cancellationToken)
    {
        var bond = await bondDetailsRepository.GetByIdAsync(updateBondDetails.Id, cancellationToken);
        if (bond is null)
            return NotFound();

        bond.Name = updateBondDetails.NameToUpdate;
        bond.Issuer = updateBondDetails.IssuerToUpdate;
        bond.UnitValue = updateBondDetails.UnitValueToUpdate;

        if (!await bondDetailsRepository.UpdateAsync(bond, cancellationToken))
            return NotFound();

        return NoContent();
    }

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        if (!await bondDetailsRepository.DeleteAsync(id, cancellationToken))
            return NotFound();

        return NoContent();
    }

    [HttpPost("{bondDetailsId:int}/calculation-methods")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddCalculationMethod(int bondDetailsId, [FromBody] BondCalculationMethod calculationMethod, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(calculationMethod.DateOperator))
            return BadRequest(_unsupportedDateOperator);

        if (!await bondService.AddCalculationMethodAsync(bondDetailsId, calculationMethod, cancellationToken))
            return NotFound();

        return NoContent();
    }

    [HttpDelete("{bondDetailsId:int}/calculation-methods/{calculationMethodId:int}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveCalculationMethod(int bondDetailsId, int calculationMethodId, CancellationToken cancellationToken)
    {
        if (!await bondService.RemoveCalculationMethodAsync(bondDetailsId, calculationMethodId, cancellationToken))
            return NotFound();

        return NoContent();
    }
}
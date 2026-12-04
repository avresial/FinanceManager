using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Transactions.Import.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Api.Features.Transactions.Import.Controllers;

[Authorize]
[Route("api/[controller]")]
[ApiController]
[Tags("CSV Header Mappings")]
public class CsvHeaderMappingController(ICsvHeaderMappingService mappingService) : ControllerBase
{
    /// <summary>
    /// Get suggested header mappings based on previously saved mappings.
    /// </summary>
    [HttpPost("SuggestMappings")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<HeaderMappingResultDto>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SuggestMappings([FromBody] IEnumerable<string> headers, [FromQuery] bool investment = false)
    {
        if (headers is null || !headers.Any())
            return BadRequest("Headers list is required and cannot be empty.");

        var suggestions = await mappingService.GetSuggestedMappingsAsync(headers, investment);

        return Ok(suggestions);
    }

    /// <summary>
    /// Save or update header mappings for the user.
    /// </summary>
    [HttpPost("SaveMappings")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SaveMappings([FromBody] SaveMappingRequestDto mappingRequest, [FromQuery] bool investment = false)
    {
        if (mappingRequest is null || !mappingRequest.Mappings.Any())
            return BadRequest("Mapping request is required and cannot be empty.");

        try
        {
            await mappingService.SaveMappingsAsync(mappingRequest, investment);
            return Ok();
        }
        catch (ValidationException ex)
        {
            return BadRequest(ex.Message);
        }
    }
}
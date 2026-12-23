using FinanceManager.Application.Labels.Suggestions;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Labels.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
[Tags("Financial Labels")]
public class FinancialLabelController(
    IFinancialLabelsRepository financialLabelsRepository,
    ILabelSuggestionAiService labelSuggestionAiService) : ControllerBase
{
    private const string _salaryUseMessage = "The savings rate and the investment rate use it to find salary payments.";
    private const string _salaryExistsMessage = $"A \"{WellKnownFinancialLabels.Salary}\" label already exists. {_salaryUseMessage}";

    [HttpGet("get-by-id")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FinancialLabel))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromQuery] int id, CancellationToken cancellationToken = default) =>
        Ok(await financialLabelsRepository.GetLabelsById(id, cancellationToken));

    [HttpGet("get-by-index-and-count")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<FinancialLabel>))]
    public async Task<IActionResult> GetByIndexAndCount([FromQuery] int index, [FromQuery] int count, CancellationToken cancellationToken = default) =>
        Ok(await financialLabelsRepository.GetLabels(cancellationToken).Skip(index).Take(count).ToListAsync(cancellationToken));

    [HttpGet("get-count")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(int))]
    public async Task<IActionResult> GetCount(CancellationToken cancellationToken = default) => Ok(await financialLabelsRepository.GetCount(cancellationToken));

    [HttpPost("add")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(int))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Add(AddFinancialLabel addFinancialLabel, CancellationToken cancellationToken = default)
    {
        if (WellKnownFinancialLabels.IsSalary(addFinancialLabel.Name) && (await GetSalaryLabelIds(cancellationToken)).Count > 0)
            return Conflict(_salaryExistsMessage);

        return Ok(await financialLabelsRepository.Add(addFinancialLabel.Name, cancellationToken));
    }

    [HttpPost("update-name")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateName([FromQuery] int id, string name, CancellationToken cancellationToken = default)
    {
        var salaryLabelIds = await GetSalaryLabelIds(cancellationToken);
        var staysSalary = WellKnownFinancialLabels.IsSalary(name);
        if (!staysSalary && IsOnlySalaryLabel(salaryLabelIds, id))
            return Conflict($"The \"{WellKnownFinancialLabels.Salary}\" label cannot be renamed. {_salaryUseMessage}");
        if (staysSalary && salaryLabelIds.Count > 0 && !salaryLabelIds.Contains(id))
            return Conflict(_salaryExistsMessage);

        return Ok(await financialLabelsRepository.UpdateName(id, name, cancellationToken));
    }

    [HttpPost("add-classification")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AddClassification(AddFinancialLabelClassification classification, CancellationToken cancellationToken = default)
    {
        if (!FinancialLabelClassificationCatalog.TryNormalize(classification.Kind, classification.Value, out string normalizedKind, out string normalizedValue))
            return BadRequest("Invalid financial label classification.");

        return Ok(await financialLabelsRepository.AddClassification(classification.LabelId, normalizedKind, normalizedValue, cancellationToken));
    }

    [HttpDelete("delete")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromQuery] int id, CancellationToken cancellationToken = default)
    {
        if (IsOnlySalaryLabel(await GetSalaryLabelIds(cancellationToken), id))
            return Conflict($"The \"{WellKnownFinancialLabels.Salary}\" label cannot be deleted. {_salaryUseMessage}");

        return Ok(await financialLabelsRepository.Delete(id, cancellationToken));
    }

    [HttpGet("suggestions")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IReadOnlyList<LabelSuggestion>))]
    public async Task<IActionResult> GetSuggestions(
        [FromQuery] int sampleSize = 100,
        [FromQuery] int maxSuggestions = 5,
        CancellationToken cancellationToken = default) =>
        Ok(await labelSuggestionAiService.SuggestLabels(sampleSize, maxSuggestions, cancellationToken));

    // An older database can hold duplicates; those may be cleaned up as long as one label stays.
    private static bool IsOnlySalaryLabel(List<int> salaryLabelIds, int id) => salaryLabelIds.Count == 1 && salaryLabelIds[0] == id;

    private async Task<List<int>> GetSalaryLabelIds(CancellationToken cancellationToken) =>
        await financialLabelsRepository.GetLabels(cancellationToken)
            .Where(label => WellKnownFinancialLabels.IsSalary(label.Name))
            .Select(label => label.Id)
            .ToListAsync(cancellationToken);
}
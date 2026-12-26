using FinanceManager.Application.Labels.Changes;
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
    ILabelSuggestionAiService labelSuggestionAiService,
    ILabelChangeService labelChangeService) : ControllerBase
{
    private const string _salaryUseMessage = "It is used to find salary payments for the What you keep and Investment rate cards.";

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
        var labels = await financialLabelsRepository.GetLabels(cancellationToken).ToListAsync(cancellationToken);
        if (FindByName(labels, addFinancialLabel.Name) is FinancialLabel existing)
            return Conflict(AlreadyExistsMessage(existing.Name));

        return Ok(await financialLabelsRepository.Add(addFinancialLabel.Name.Trim(), cancellationToken));
    }

    /// <param name="expectedName">When given, the label is renamed only while it still has this name, else the answer is 412.</param>
    [HttpPost("update-name")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status412PreconditionFailed)]
    public async Task<IActionResult> UpdateName([FromQuery] int id, string name, string? expectedName = null, CancellationToken cancellationToken = default) =>
        Answer(await labelChangeService.Rename(id, name, expectedName, cancellationToken), "renamed");

    [HttpPost("add-classification")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status412PreconditionFailed)]
    public async Task<IActionResult> AddClassification(AddFinancialLabelClassification classification, CancellationToken cancellationToken = default)
    {
        if (!FinancialLabelClassificationCatalog.TryNormalize(classification.Kind, classification.Value, out string normalizedKind, out string normalizedValue))
            return BadRequest("Invalid financial label classification.");

        return Answer(await labelChangeService.Classify(
            classification.LabelId, normalizedKind, normalizedValue, classification.ExpectedValue, cancellationToken), "changed");
    }

    [HttpDelete("delete")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromQuery] int id, CancellationToken cancellationToken = default) =>
        Answer(await labelChangeService.Delete(id, cancellationToken), "deleted");

    [HttpGet("suggestions")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IReadOnlyList<LabelSuggestion>))]
    public async Task<IActionResult> GetSuggestions(
        [FromQuery] int sampleSize = 100,
        [FromQuery] int maxSuggestions = 5,
        CancellationToken cancellationToken = default) =>
        Ok(await labelSuggestionAiService.SuggestLabels(sampleSize, maxSuggestions, cancellationToken));

    private IActionResult Answer(LabelChangeResult result, string verb) => result.Outcome switch
    {
        LabelChangeOutcome.ChangedMeanwhile => StatusCode(StatusCodes.Status412PreconditionFailed, "Someone else changed this label meanwhile."),
        LabelChangeOutcome.LastSalaryLabel => Conflict($"The \"{WellKnownFinancialLabels.Salary}\" label cannot be {verb}. {_salaryUseMessage}"),
        LabelChangeOutcome.NameTaken => Conflict(AlreadyExistsMessage(result.TakenName!)),
        _ => Ok(result.Outcome == LabelChangeOutcome.Saved)
    };

    private static FinancialLabel? FindByName(IEnumerable<FinancialLabel> labels, string name) =>
        labels.FirstOrDefault(label => FinancialLabelNames.Comparer.Equals(label.Name, name));

    private static string AlreadyExistsMessage(string name) => $"A label named \"{name}\" already exists.";
}
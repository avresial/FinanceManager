using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Application.Alerts.Models;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Alerts.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
[Tags("Financial Alerts")]
public sealed class FinancialAlertsController(IFinancialAlertService alertService) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IReadOnlyList<FinancialAlertDto>))]
    public async Task<IActionResult> Get(CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        var alerts = await alertService.GetAlertsAsync(userId, cancellationToken);
        return Ok(alerts.Select(FinancialAlertDto.FromEntity).ToList());
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FinancialAlertDto))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        var alert = await alertService.GetAlertByIdAsync(userId, id, cancellationToken);
        return alert is null ? NotFound() : Ok(FinancialAlertDto.FromEntity(alert));
    }

    [HttpPost]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(FinancialAlertDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(
        [FromBody] CreateFinancialAlert command,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();

        var validationError = Validate(command)
            ?? await alertService.ValidateCurrencyAsync(command.AlertType, command.CurrencyId, cancellationToken);
        if (validationError is not null)
            return BadRequest(validationError);

        var alert = await alertService.CreateAlertAsync(userId, command, cancellationToken);
        var dto = FinancialAlertDto.FromEntity(alert);
        return CreatedAtAction(nameof(Get), new { id = alert.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FinancialAlertDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateFinancialAlert command,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();

        var validationError = Validate(command)
            ?? await alertService.ValidateCurrencyAsync(command.AlertType, command.CurrencyId, cancellationToken);
        if (validationError is not null)
            return BadRequest(validationError);

        var alert = await alertService.UpdateAlertAsync(userId, id, command, cancellationToken);
        return alert is null ? NotFound() : Ok(FinancialAlertDto.FromEntity(alert));
    }

    [HttpPatch("{id:guid}/enabled")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetEnabled(
        Guid id,
        [FromBody] bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        return await alertService.SetEnabledAsync(userId, id, enabled, cancellationToken) switch
        {
            SetAlertEnabledStatus.Updated => NoContent(),
            SetAlertEnabledStatus.CurrencyRequired => BadRequest("Select a currency before enabling this alert."),
            SetAlertEnabledStatus.CurrencyInvalid => BadRequest("The alert's currency does not exist. Choose a valid currency before enabling this alert."),
            _ => NotFound()
        };
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        return await alertService.DeleteAlertAsync(userId, id, cancellationToken)
            ? NoContent()
            : NotFound();
    }

    [HttpPost("limits/{currencyId:int}")]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IReadOnlyList<AlertLimit>))]
    public async Task<IActionResult> Limits(int currencyId, [FromServices] AlertLimitService limits, CancellationToken cancellationToken)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        var outcomes = await alertService.EvaluateAlertsAsync(userId, cancellationToken);
        if (outcomes.Any(x => x.Status == AlertTriggerStatus.Error))
            return Problem("Some limits could not be checked.");

        return Ok(await limits.ConvertAsync(outcomes, currencyId, cancellationToken));
    }

    [HttpPost("evaluate")]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IReadOnlyList<AlertEvaluationOutcome>))]
    public async Task<IActionResult> Evaluate(CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        return Ok(await alertService.EvaluateAlertsAsync(userId, cancellationToken));
    }

    [HttpPost("{id:guid}/evaluate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AlertEvaluationOutcome))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Evaluate(
        Guid id,
        [FromQuery] bool includeAllMatchingTransactions = false,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        var outcome = await alertService.EvaluateAlertAsync(
            userId,
            id,
            cancellationToken,
            includeAllMatchingTransactions);
        return outcome is null ? NotFound() : Ok(outcome);
    }

    private static string? Validate(CreateFinancialAlert command)
    {
        if (command is null)
            return "Alert payload is required.";

        if (!Enum.IsDefined(command.AlertType)
            || !Enum.IsDefined(command.ComparisonOperator)
            || !Enum.IsDefined(command.EvaluationPeriod))
            return "Alert enum values are invalid.";

        if (string.IsNullOrWhiteSpace(command.Title) || command.Title.Trim().Length > 200)
            return "Title is required and must be at most 200 characters.";

        if (command.MerchantName?.Length > 200 || command.LabelName?.Length > 200)
            return "Scope names must be at most 200 characters.";

        return null;
    }

    private static string? Validate(UpdateFinancialAlert command)
    {
        if (command is null)
            return "Alert payload is required.";

        if (!Enum.IsDefined(command.AlertType)
            || !Enum.IsDefined(command.ComparisonOperator)
            || !Enum.IsDefined(command.EvaluationPeriod))
            return "Alert enum values are invalid.";

        if (string.IsNullOrWhiteSpace(command.Title) || command.Title.Trim().Length > 200)
            return "Title is required and must be at most 200 characters.";

        if (command.MerchantName?.Length > 200 || command.LabelName?.Length > 200)
            return "Scope names must be at most 200 characters.";

        return null;
    }
}
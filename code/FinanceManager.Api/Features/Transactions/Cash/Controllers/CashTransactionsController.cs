using FinanceManager.Api.Features.Dashboard.Extensions;
using FinanceManager.Api.Features.Labels.Services;
using FinanceManager.Api.Features.Transactions.Cash.Hubs;
using FinanceManager.Api.Features.Transactions.Cash.Services;
using FinanceManager.Api.Features.Transactions.Shared.Validation;
using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Application.Transactions.Export;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions;
using FinanceManager.Contracts.Transactions.Cash;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Exports;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.SignalR;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace FinanceManager.Api.Features.Transactions.Cash.Controllers;

/// <summary>
/// The caller's cash entries pooled per currency. An entry belongs to its owner (<c>UserId</c>) and needs no account;
/// an entry or job of someone else is reported as not found.
/// </summary>
[Authorize]
[ApiController]
[Route("api/transactions/cash")]
[Tags("Owner Cash Transactions")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class CashTransactionsController(
    ITransactionEntryRepository<CashEntry> entryRepository,
    ICurrencyRepository currencyRepository,
    IFinancialLabelsRepository labelsRepository,
    IUserPlanVerifier userPlanVerifier,
    ITransactionRuleService transactionRuleService,
    IFinancialAlertService financialAlertService,
    ICashTransactionReader cashTransactionReader,
    ILabelSetterChannel labelSetterChannel,
    IGuestSessionAccessor guestSessionAccessor,
    ICsvExportService<CashExportDto> csvExportService) : ControllerBase
{
    private const int _maxBatchEntryIds = 100;

    /// <summary>The caller's entries with exactly these ids (1 to 100), newest first. Ids that are missing or belong to someone else are skipped.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<CurrencyTransactionLogItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetByIds([FromQuery] long[] entryIds, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        var ids = entryIds.Distinct().ToArray();
        if (ids.Length is 0 or > _maxBatchEntryIds || ids.Any(id => id <= 0))
            return BadRequest($"Provide between 1 and {_maxBatchEntryIds} positive entry ids.");

        var entries = await cashTransactionReader.GetByIds(ownerId, ids, cancellationToken);
        return Ok(entries.Select(entry => entry.ToLogItemDto()).ToList());
    }

    [HttpPost]
    [ProducesResponseType<CurrencyTransactionLogItemDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(CreateCashEntryRequest request, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        OwnerEntryRequestValidation.ValidateFields(ModelState, request.PostingDate, request.Description, descriptionRequired: true, request.ContractorDetails);
        if (!ModelState.IsValid)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);
        if (await currencyRepository.GetCurrency(request.CurrencyId, cancellationToken) is not Currency currency) return BadRequest("Unknown currency.");
        if (await OwnerEntryRequestValidation.ResolveLabels(labelsRepository, request.LabelIds, cancellationToken) is not List<FinancialLabel> labels)
            return BadRequest("Unknown label ID.");
        if (!await userPlanVerifier.CanAddMoreEntries(ownerId))
            return BadRequest("Too many entries. In order to add this entry upgrade to higher tier or delete existing one.");

        var entry = new CashEntry(0, request.PostingDate, request.ValueChange)
        {
            UserId = ownerId,
            CurrencyId = currency.Id,
            Description = request.Description,
            ContractorDetails = request.ContractorDetails,
            Labels = labels,
        };
        await transactionRuleService.ApplyToEntryAsync(ownerId, entry, cancellationToken);

        if (!await entryRepository.Add(entry, cancellationToken)) return BadRequest("Cannot add this entry.");

        await QueueLabeling(ownerId, entry, cancellationToken);
        await financialAlertService.EvaluateAlertsAsync(ownerId, cancellationToken);
        return await Persisted(ownerId, entry.EntryId, currency.ShortName, cancellationToken);
    }

    [HttpPut("{entryId:long}")]
    [ProducesResponseType<CurrencyTransactionLogItemDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(long entryId, UpdateCashEntryRequest request, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        OwnerEntryRequestValidation.ValidateFields(ModelState, request.PostingDate, request.Description, descriptionRequired: true, request.ContractorDetails);
        if (!ModelState.IsValid)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        var existing = await entryRepository.GetByOwner(ownerId, entryId, cancellationToken);
        if (existing is null) return NotFound();

        // Omitted label ids keep the labels; an explicit list, even an empty one, replaces them.
        var labels = request.LabelIds is null
            ? existing.Labels.ToList()
            : await OwnerEntryRequestValidation.ResolveLabels(labelsRepository, request.LabelIds, cancellationToken);
        if (labels is null) return BadRequest("Unknown label ID.");

        // The entry keeps its persisted currency, and its owner and account link never come from the request.
        var entry = new CashEntry(entryId, request.PostingDate, request.ValueChange)
        {
            UserId = ownerId,
            CurrencyId = existing.CurrencyId,
            Description = request.Description,
            ContractorDetails = request.ContractorDetails,
            Labels = labels,
        };
        await transactionRuleService.ApplyToEntryAsync(ownerId, entry, cancellationToken);

        if (!await entryRepository.UpdateByOwner(ownerId, entry, cancellationToken)) return NotFound();

        await financialAlertService.EvaluateAlertsAsync(ownerId, cancellationToken);
        return await Persisted(ownerId, entryId, currencyCode: null, cancellationToken);
    }

    [HttpDelete("{entryId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(long entryId, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        if (!await entryRepository.DeleteByOwner(ownerId, entryId, cancellationToken)) return NotFound();

        await financialAlertService.EvaluateAlertsAsync(ownerId, cancellationToken);
        return NoContent();
    }

    [HttpPost("import")]
    [RequestSizeLimit(RequestBodySizeLimits.ImportEndpointBytes)]
    [ProducesResponseType<CurrencyImportJobStartResponseDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> StartImport(
        [FromQuery, BindRequired] int currencyId,
        [FromBody] IReadOnlyList<CurrencyEntryImportRecordDto> entries,
        [FromServices] ICashImportJobStore jobStore,
        [FromServices] ICashImportJobChannel jobChannel,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        if (entries is null || entries.Count == 0) return BadRequest("No import data provided.");
        if (await currencyRepository.GetCurrency(currencyId, cancellationToken) is null) return BadRequest("Unknown currency.");

        var jobId = jobStore.CreateOwnerJob(ownerId, currencyId, entries.Count);
        await jobChannel.QueueJob(new CashImportJobRequest(jobId, ownerId, currencyId, entries, guestSessionAccessor.GuestUserId), cancellationToken);

        return Accepted(new CurrencyImportJobStartResponseDto(jobId));
    }

    [HttpGet("export")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Export(
        [FromQuery, BindRequired] int currencyId,
        [FromQuery, BindRequired] DateTime startDate,
        [FromQuery, BindRequired] DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        var start = TransactionLogQuery.AsUtc(startDate);
        var end = TransactionLogQuery.AsUtc(endDate);
        if (start > end) return BadRequest("Start must be on or before end.");
        if (await currencyRepository.GetCurrency(currencyId, cancellationToken) is not Currency currency) return BadRequest("Unknown currency.");

        var csv = await csvExportService.GetOwnerExportResults(ownerId, currencyId, start, end, cancellationToken);
        var fileName = $"cash-{currency.ShortName.ToLowerInvariant()}-{start:yyyyMMdd}-{end:yyyyMMdd}.csv";
        return File(Encoding.UTF8.GetBytes(csv), "text/csv", fileName);
    }

    /// <summary>The posting dates of the caller's oldest and newest entry of one currency, which bound what an export can cover. No content when there are none.</summary>
    [HttpGet("export/range")]
    [ProducesResponseType<TransactionEntryDateRangeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportRange([FromQuery, BindRequired] int currencyId, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        if (await currencyRepository.GetCurrency(currencyId, cancellationToken) is null) return BadRequest("Unknown currency.");

        var range = await entryRepository.GetPostingDateRangeByOwner(ownerId, currencyId, cancellationToken);
        return range is (DateTime first, DateTime last)
            ? Ok(new TransactionEntryDateRangeDto(TransactionLogQuery.AsUtc(first), TransactionLogQuery.AsUtc(last)))
            : NoContent();
    }

    // Guest sandboxes are ephemeral and never reach the shared label worker; only real owners' unlabelled, described entries are queued.
    private async Task QueueLabeling(int ownerId, CashEntry entry, CancellationToken cancellationToken)
    {
        if (guestSessionAccessor.IsGuest || ownerId <= 0 || entry.EntryId == 0 || entry.Labels.Count != 0) return;
        if (string.IsNullOrWhiteSpace(entry.Description) && string.IsNullOrWhiteSpace(entry.ContractorDetails)) return;

        await labelSetterChannel.QueueEntries(ownerId, [entry.EntryId], cancellationToken);
    }

    // The exact row the write produced, read back by its generated id with its labels.
    private async Task<IActionResult> Persisted(int ownerId, long entryId, string? currencyCode, CancellationToken cancellationToken)
    {
        var saved = await entryRepository.GetByOwner(ownerId, entryId, cancellationToken);
        if (saved is null) return NotFound();

        currencyCode ??= (await currencyRepository.GetCurrency(saved.CurrencyId, cancellationToken))?.ShortName;
        return Ok(saved.ToLogItemDto(currencyCode));
    }

    [HttpGet("import/jobs/{jobId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(CurrencyImportJobStatusDto))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult ImportStatus(
        Guid jobId,
        [FromServices] ICashImportJobStore jobStore)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();
        if (!jobStore.TryGetStatus(jobId, userId, out var status) || status is null)
            return NotFound("Import job not found.");

        return Ok(status);
    }

    [HttpPost("import/jobs/{jobId:guid}/resolve")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(CurrencyImportJobStatusDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ResolveAsyncImportConflicts(
        Guid jobId,
        [FromBody] CurrencyImportResolveConflictsRequestDto request,
        [FromServices] ICashImportService importService,
        [FromServices] ICacheInvalidator dashboardCacheInvalidator,
        [FromServices] ILogger<CashTransactionsController> logger,
        [FromServices] ICashImportJobStore jobStore,
        [FromServices] IHubContext<CashImportHub> hub)
    {
        if (request is null || request.JobId != jobId || request.Decisions.Count == 0)
            return BadRequest("Provide conflict decisions for the requested job.");

        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var userId)) return Forbid();

        if (!jobStore.TryGetCurrencyId(jobId, userId, out var currencyId))
            return NotFound("Import job not found.");

        if (request.Decisions.Any(decision => decision.PickImported == decision.PickExisting))
            return BadRequest("Each decision must pick exactly one side.");
        if (!jobStore.TryGetStatus(jobId, userId, out var current) || current is null)
            return NotFound("Import job not found.");
        var unknown = request.Decisions.FirstOrDefault(decision => current.Conflicts.All(conflict => conflict.ConflictId != decision.ConflictId));
        if (unknown is not null)
            return NotFound($"Conflict {unknown.ConflictId} was not found.");

        // A decision applies to its conflict's whole day: imported replaces the day, existing keeps it as it is.
        var conflictDays = current.Conflicts.ToDictionary(conflict => conflict.ConflictId, conflict => conflict.Conflict.DateTime.Date);
        var dayDecisions = request.Decisions
            .GroupBy(decision => conflictDays[decision.ConflictId])
            .Select(day => (Day: day.Key, Sides: day.Select(decision => decision.PickImported).Distinct().ToList()))
            .ToList();
        if (dayDecisions.Any(day => day.Sides.Count > 1))
            return BadRequest("Pick the same side for every conflict of a day.");

        var anyApplied = false;
        try
        {
            // Every day this request resolves, on either side, so a failure can reopen all of them together.
            List<DateTime> resolvedDays = [];
            List<CurrencyEntryImport> replacementRows = [];
            var anyImported = false;
            foreach (var (day, sides) in dayDecisions)
            {
                if (!jobStore.TryResolveDay(jobId, userId, day, sides[0], out var newlyResolved, out var replacement))
                {
                    ReopenDays(jobStore, jobId, userId, resolvedDays);
                    return NotFound($"No conflict of {day:yyyy-MM-dd} was found.");
                }

                // An already resolved day stays a no-op.
                if (!newlyResolved)
                    continue;

                resolvedDays.Add(day);
                if (replacement is not null)
                {
                    anyImported = true;
                    replacementRows.AddRange(replacement);
                }
            }

            if (anyImported)
            {
                bool replaced;
                try
                {
                    replaced = await importService.ReplaceOwnerDays(userId, currencyId, replacementRows, HttpContext.RequestAborted);
                }
                catch
                {
                    ReopenDays(jobStore, jobId, userId, resolvedDays);
                    throw;
                }

                if (!replaced)
                {
                    ReopenDays(jobStore, jobId, userId, resolvedDays);
                    return Problem(statusCode: StatusCodes.Status500InternalServerError, title: "Could not save the decision.",
                        detail: "The imported days could not be saved and nothing was changed; check the import status and retry.");
                }

                anyApplied = true;
            }
        }
        catch (InvalidOperationException ex)
        {
            // The plan limit is rechecked for what the replaced days add.
            return BadRequest(ex.Message);
        }
        finally
        {
            if (anyApplied)
            {
                await dashboardCacheInvalidator.InvalidateUser(userId);
                // Alerts are a side effect: a failure here must not replace the response the decisions earned.
                try
                {
                    await financialAlertService.EvaluateAlertsAsync(userId, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Alert evaluation failed after resolving import conflicts.");
                }
            }
        }

        if (!jobStore.TryGetStatus(jobId, userId, out var status) || status is null)
            return NotFound("Import job not found.");

        await hub.Clients.Group(CashImportHub.GetJobGroupName(jobId)).SendAsync("ImportStatusUpdated", status);
        return Ok(status);
    }

    private static void ReopenDays(ICashImportJobStore jobStore, Guid jobId, int userId, IEnumerable<DateTime> days)
    {
        foreach (var day in days)
            jobStore.TryReopenDay(jobId, userId, day);
    }
}
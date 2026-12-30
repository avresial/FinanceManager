using FinanceManager.Api.Features.Dashboard.Extensions;
using FinanceManager.Api.Features.Transactions.Shared.Validation;
using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Bonds.Details;
using FinanceManager.Application.Transactions.Export;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Domain.Transactions.Bonds.Exports;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Globalization;
using System.Text;

namespace FinanceManager.Api.Features.Transactions.Bonds.Controllers;

/// <summary>
/// The caller's bond entries pooled per bond definition. An entry belongs to its owner (<c>UserId</c>) and needs no
/// account; an entry of someone else is reported as not found.
/// </summary>
[Authorize]
[ApiController]
[Route("api/transactions/bonds")]
[Tags("Owner Bond Transactions")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class BondTransactionsController(
    ITransactionEntryRepository<BondEntry> entryRepository,
    IBondDetailsRepository bondDetailsRepository,
    IFinancialLabelsRepository labelsRepository,
    IUserPlanVerifier userPlanVerifier,
    IBondImportService importService,
    IFinancialAlertService financialAlertService,
    ICsvExportService<BondExportDto> csvExportService) : ControllerBase
{
    private const string _unitPrecisionMessage = "Bond units can have at most 2 decimal places.";

    [HttpGet("matured-holdings")]
    [ProducesResponseType<IReadOnlyList<MaturedBondHoldingDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMaturedHoldings(
        [FromServices] MaturedBondHoldingsService holdings,
        CancellationToken cancellationToken)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        return Ok(await holdings.GetAsync(ownerId, cancellationToken));
    }

    [HttpGet("redemption-candidates")]
    [ProducesResponseType<IReadOnlyList<BondRedemptionCandidateDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRedemptionCandidates(
        [FromServices] BondRedemptionReviewService review, CancellationToken cancellationToken)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        return Ok(await review.GetAsync(ownerId, cancellationToken));
    }

    [HttpPost("{entryId:long}/confirm-full-redemption")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ConfirmFullRedemption(long entryId, ConfirmBondRedemptionRequest request,
        [FromServices] BondRedemptionReviewService review, CancellationToken cancellationToken)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        if (!request.ConfirmFullRedemption) return BadRequest("Confirm that you redeemed all units of this bond.");
        if (!await review.ConfirmAsync(ownerId, entryId, request, cancellationToken))
            return Conflict("The position no longer matches this correction. Reload the report and review the current sale.");

        await financialAlertService.CheckAfterWriteAsync(ownerId, cancellationToken);
        return NoContent();
    }

    [HttpPost]
    [ProducesResponseType<BondTransactionLogItemDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(SaveBondEntryRequest request, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        Validate(request);
        if (!ModelState.IsValid)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);
        var bond = (await bondDetailsRepository.GetByIdsAsync([request.BondDetailsId], cancellationToken)).FirstOrDefault();
        if (bond is null) return BadRequest(UnknownBondException.Reason);
        if (await OwnerEntryRequestValidation.ResolveLabels(labelsRepository, request.LabelIds, cancellationToken) is not List<FinancialLabel> labels)
            return BadRequest("Unknown label ID.");
        if (!await userPlanVerifier.CanAddMoreEntries(ownerId))
            return BadRequest("Too many entries. In order to add this entry upgrade to higher tier or delete existing one.");

        // The repository stamps a non-UTC time as UTC without converting it; convert here, as the persistence converter does for updates and cash.
        var entry = new BondEntry(0, request.PostingDate.ToUniversalTime(), request.ValueChange, bond.Id)
        {
            UserId = ownerId,
            Description = request.Description ?? string.Empty,
            Labels = labels,
        };
        try
        {
            if (!await entryRepository.Add(entry, cancellationToken)) return BadRequest("Cannot add this entry.");
        }
        catch (UnknownBondException ex)
        {
            return BadRequest(ex.Message);
        }

        await financialAlertService.CheckAfterWriteAsync(ownerId, cancellationToken);
        return await Persisted(ownerId, entry.EntryId, cancellationToken);
    }

    [HttpPut("{entryId:long}")]
    [ProducesResponseType<BondTransactionLogItemDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(long entryId, SaveBondEntryRequest request, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        Validate(request);
        if (!ModelState.IsValid)
            return ValidationProblem(statusCode: StatusCodes.Status400BadRequest, modelStateDictionary: ModelState);

        var existing = await entryRepository.GetByOwner(ownerId, entryId, cancellationToken);
        if (existing is null) return NotFound();

        // An unchanged definition stays valid even when its catalog record has since gone.
        if (request.BondDetailsId != existing.BondDetailsId
            && (await bondDetailsRepository.GetByIdsAsync([request.BondDetailsId], cancellationToken)).Count == 0)
            return BadRequest(UnknownBondException.Reason);

        // Omitted label ids keep the labels; an explicit list, even an empty one, replaces them.
        var labels = request.LabelIds is null
            ? existing.Labels.ToList()
            : await OwnerEntryRequestValidation.ResolveLabels(labelsRepository, request.LabelIds, cancellationToken);
        if (labels is null) return BadRequest("Unknown label ID.");

        // The owner and account link never come from the request.
        var entry = new BondEntry(entryId, request.PostingDate, request.ValueChange, request.BondDetailsId)
        {
            UserId = ownerId,
            Description = request.Description ?? string.Empty,
            Labels = labels,
        };
        try
        {
            if (!await entryRepository.UpdateByOwner(ownerId, entry, cancellationToken)) return NotFound();
        }
        catch (UnknownBondException ex)
        {
            return BadRequest(ex.Message);
        }

        await financialAlertService.CheckAfterWriteAsync(ownerId, cancellationToken);
        return await Persisted(ownerId, entryId, cancellationToken);
    }

    [HttpDelete("{entryId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(long entryId, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        if (!await entryRepository.DeleteByOwner(ownerId, entryId, cancellationToken)) return NotFound();

        await financialAlertService.CheckAfterWriteAsync(ownerId, cancellationToken);
        return NoContent();
    }

    /// <summary>Imports rows for any of the caller's bond definitions. Rows that overlap existing entries are returned as conflicts.</summary>
    [HttpPost("import")]
    [RequestSizeLimit(RequestBodySizeLimits.ImportEndpointBytes)]
    [ProducesResponseType<BondImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Import([FromBody] IReadOnlyList<BondEntryImportRecordDto> entries, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        if (entries is null || entries.Count == 0) return BadRequest("No import data provided.");
        if (!await AllDefinitionsExist(entries, cancellationToken)) return BadRequest(UnknownBondException.Reason);
        if (UnitPrecisionError(entries) is string precisionError) return BadRequest(precisionError);

        try
        {
            var result = await importService.ImportOwnerEntries(ownerId, ToImports(entries), cancellationToken);
            await financialAlertService.CheckAfterWriteAsync(ownerId, cancellationToken);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            // The plan limit is checked for the whole input before anything is written.
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// Makes each (day, bond definition) the caller kept the imported side for match the file after reviewing import
    /// conflicts. Submit every file row of each accepted day and definition: the caller's entries there that match a row
    /// stay untouched, the others are deleted and the unmatched rows inserted in one atomic operation, so a retry gives
    /// the same result. When the saved entries of a day changed since the review, nothing is saved and the conflict answer
    /// holds the fresh comparison of the changed days.
    /// </summary>
    [HttpPost("import/resolve")]
    [RequestSizeLimit(RequestBodySizeLimits.ImportEndpointBytes)]
    [ProducesResponseType<BondImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<BondImportResult>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ResolveImport([FromBody] BondImportResolveRequestDto request, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        var acceptedEntries = request.Rows;
        if (acceptedEntries.Count == 0) return BadRequest("No accepted rows provided.");
        if (!await AllDefinitionsExist(acceptedEntries, cancellationToken)) return BadRequest(UnknownBondException.Reason);
        if (UnitPrecisionError(acceptedEntries) is string precisionError) return BadRequest(precisionError);

        try
        {
            var result = await importService.ReplaceOwnerDays(ownerId, ToImports(acceptedEntries), request.ReviewedDays, cancellationToken);
            if (result.Conflicts.Count != 0) return Conflict(result);

            await financialAlertService.CheckAfterWriteAsync(ownerId, cancellationToken);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("export")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Export(
        [FromQuery, BindRequired] int bondDetailsId,
        [FromQuery, BindRequired] DateTime startDate,
        [FromQuery, BindRequired] DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();

        var start = TransactionLogQuery.AsUtc(startDate);
        var end = TransactionLogQuery.AsUtc(endDate);
        if (start > end) return BadRequest("Start must be on or before end.");
        if (await bondDetailsRepository.GetByIdAsync(bondDetailsId, cancellationToken) is null) return BadRequest(UnknownBondException.Reason);

        var csv = await csvExportService.GetOwnerExportResults(ownerId, bondDetailsId, start, end, cancellationToken);
        var fileName = $"bond-{bondDetailsId}-{start:yyyyMMdd}-{end:yyyyMMdd}.csv";
        return File(Encoding.UTF8.GetBytes(csv), "text/csv", fileName);
    }

    /// <summary>The posting dates of the caller's oldest and newest entry of one bond definition, which bound what an export can cover. No content when there are none.</summary>
    [HttpGet("export/range")]
    [ProducesResponseType<TransactionEntryDateRangeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportRange([FromQuery, BindRequired] int bondDetailsId, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.TryGetOwnerId(User, out var ownerId)) return Forbid();
        if (await bondDetailsRepository.GetByIdAsync(bondDetailsId, cancellationToken) is null) return BadRequest(UnknownBondException.Reason);

        var range = await entryRepository.GetPostingDateRangeByOwner(ownerId, bondDetailsId, cancellationToken);
        return range is (DateTime first, DateTime last)
            ? Ok(new TransactionEntryDateRangeDto(TransactionLogQuery.AsUtc(first), TransactionLogQuery.AsUtc(last)))
            : NoContent();
    }

    private void Validate(SaveBondEntryRequest request)
    {
        OwnerEntryRequestValidation.ValidateFields(ModelState, request.PostingDate, request.Description, descriptionRequired: false);
        if (!BondEntry.HasStorableUnits(request.ValueChange))
            ModelState.AddModelError(nameof(request.ValueChange), _unitPrecisionMessage);
    }

    // The whole file is refused before anything is written, so a day is never imported or replaced in part.
    private static string? UnitPrecisionError(IEnumerable<BondEntryImportRecordDto> records) =>
        records.FirstOrDefault(record => !BondEntry.HasStorableUnits(record.ValueChange)) is BondEntryImportRecordDto record
            ? string.Create(CultureInfo.InvariantCulture, $"{_unitPrecisionMessage} The row dated {record.PostingDate:yyyy-MM-dd} has {record.ValueChange}.")
            : null;

    private static IEnumerable<BondEntryImport> ToImports(IEnumerable<BondEntryImportRecordDto> records) =>
        records.Select(e => new BondEntryImport(e.PostingDate, e.ValueChange, e.BondDetailsId, e.Description ?? string.Empty));

    private async Task<bool> AllDefinitionsExist(IEnumerable<BondEntryImportRecordDto> records, CancellationToken cancellationToken)
    {
        var ids = records.Select(e => e.BondDetailsId).Distinct().ToList();
        return (await bondDetailsRepository.GetNamesByIdsAsync(ids, cancellationToken)).Count == ids.Count;
    }

    // The exact row the write produced, read back by its generated id with its labels and catalog metadata.
    private async Task<IActionResult> Persisted(int ownerId, long entryId, CancellationToken cancellationToken)
    {
        var saved = await entryRepository.GetByOwner(ownerId, entryId, cancellationToken);
        if (saved is null) return NotFound();

        var bond = (await bondDetailsRepository.GetByIdsAsync([saved.BondDetailsId], cancellationToken)).FirstOrDefault();
        return Ok(saved.ToLogItemDto(bond?.Currency.ShortName, bond?.Name));
    }
}
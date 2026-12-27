using FinanceManager.Domain.Transactions.Bonds.Imports;
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Domain.Transactions.Bonds.Dtos;

/// <summary>Every file row of the accepted days, and those days as the review showed them. A day without its review is refused as outdated.</summary>
public record BondImportResolveRequestDto(
    [Required] IReadOnlyList<BondEntryImportRecordDto> Rows,
    [Required] IReadOnlyList<BondImportReviewedDay> ReviewedDays);
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Domain.Transactions.Bonds.Imports;

/// <summary>The saved entries of one bond and UTC day as a review showed them. The caller sends it back unchanged with its choice.</summary>
public record BondImportReviewedDay(DateOnly Date, int BondDetailsId, [Required, StringLength(128)] string SavedFingerprint);
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Domain.Labels.Commands;

public record AddFinancialLabelClassification(
    [Range(1, int.MaxValue)] int LabelId,
    [Required, StringLength(64)] string Kind,
    [Required, StringLength(256)] string Value,
    // When given, the value is set only while the label still has this one.
    [StringLength(256)] string? ExpectedValue = null);
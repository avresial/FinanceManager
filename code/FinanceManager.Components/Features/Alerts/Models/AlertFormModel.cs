using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Enums;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceManager.Components.Features.Alerts.Models;

/// <summary>
/// Editable alert form. Only the target field that belongs to the selected <see cref="AlertType"/>
/// (currency, label or merchant) is sent; the others are kept in the form but dropped on save.
/// </summary>
public sealed partial class AlertFormModel
{
    public const string TitleField = "title";
    public const string LimitField = "limit";
    public const string CurrencyField = "currency";

    public string Title { get; set; } = string.Empty;
    public AlertType AlertType { get; set; } = AlertType.AccountBalance;
    public bool IsEnabled { get; set; } = true;
    public AlertComparisonOperator ComparisonOperator { get; set; } = AlertComparisonOperator.GreaterThan;
    /// <summary>The limit as it was typed.</summary>
    public string Limit { get; set; } = string.Empty;
    public AlertEvaluationPeriod EvaluationPeriod { get; set; } = AlertEvaluationPeriod.CurrentMonth;
    public int? CurrencyId { get; set; }
    public string LabelName { get; set; } = string.Empty;
    public string MerchantName { get; set; } = string.Empty;

    /// <summary>Cash alert types compare amounts in one currency, so the form must offer and require one.</summary>
    public bool RequiresCurrency => AlertType.RequiresCurrency();

    /// <summary>The currency to save, or null when the alert type has no currency.</summary>
    public int? TargetCurrencyId => RequiresCurrency ? CurrencyId : null;

    /// <summary>The limit as a number, or null when it is none.</summary>
    public decimal? Threshold => ParseLimit(Limit);

    public AlertFormErrors Validate() => new(
        string.IsNullOrWhiteSpace(Title) ? "Give the alert a name." : null,
        Threshold is null ? "Enter a number." : null,
        RequiresCurrency && CurrencyId is null ? "Choose one." : null);

    public static AlertFormModel FromDto(FinancialAlertDto alert) => new()
    {
        Title = alert.Title,
        AlertType = alert.AlertType,
        IsEnabled = alert.IsEnabled,
        ComparisonOperator = alert.ComparisonOperator,
        Limit = MoneyFormatter.FormatPrecise(alert.Threshold),
        EvaluationPeriod = alert.EvaluationPeriod,
        CurrencyId = alert.CurrencyId,
        LabelName = alert.LabelName ?? string.Empty,
        MerchantName = alert.MerchantName ?? string.Empty,
    };

    public CreateFinancialAlert ToCreateCommand() => new(
        Title.Trim(),
        AlertType,
        ComparisonOperator,
        Threshold ?? throw new InvalidOperationException("The limit is not a number."),
        EvaluationPeriod,
        TargetCurrencyId,
        null,
        TargetLabelName,
        TargetMerchantName,
        null);

    public UpdateFinancialAlert ToUpdateCommand() => new(
        Title.Trim(),
        AlertType,
        IsEnabled,
        ComparisonOperator,
        Threshold ?? throw new InvalidOperationException("The limit is not a number."),
        EvaluationPeriod,
        TargetCurrencyId,
        null,
        TargetLabelName,
        TargetMerchantName,
        null);

    private string? TargetLabelName => AlertType == AlertType.CategorySpending ? NullIfWhiteSpace(LabelName) : null;

    private string? TargetMerchantName => AlertType == AlertType.MerchantSpending ? NullIfWhiteSpace(MerchantName) : null;

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // Reads 1,250.50 as the app writes it, and also 1 250,50 and 1.250,50. A comma before exactly three digits stands for
    // thousands, because the app itself writes them that way. Anything that could mean something else is no number.
    private static decimal? ParseLimit(string text)
    {
        var number = string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
        if (CommaThousands.IsMatch(number)) number = number.Replace(",", string.Empty);
        else if (DotThousands.IsMatch(number)) number = number.Replace(".", string.Empty);
        else if (!Ungrouped.IsMatch(number)) return null;

        return decimal.TryParse(number.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var limit) ? limit : null;
    }

    [GeneratedRegex(@"^[+-]?[1-9][0-9]{0,2}(,[0-9]{3})+(\.[0-9]*)?$")]
    private static partial Regex CommaThousands { get; }

    [GeneratedRegex(@"^[+-]?[1-9][0-9]{0,2}((\.[0-9]{3})+,[0-9]*|(\.[0-9]{3}){2,})$")]
    private static partial Regex DotThousands { get; }

    [GeneratedRegex("^[+-]?([0-9]+([.,][0-9]*)?|[.,][0-9]+)$")]
    private static partial Regex Ungrouped { get; }
}
namespace FinanceManager.Components.Features.Alerts.Models;

/// <summary>What is wrong with the fields of the alert form; null for a field that is fine.</summary>
public sealed record AlertFormErrors(string? Title = null, string? Limit = null, string? Currency = null)
{
    public static readonly AlertFormErrors None = new();

    /// <summary>The name of the first field to correct, from top to bottom.</summary>
    public string? FirstField =>
        Title is not null ? AlertFormModel.TitleField
        : Limit is not null ? AlertFormModel.LimitField
        : Currency is not null ? AlertFormModel.CurrencyField
        : null;
}
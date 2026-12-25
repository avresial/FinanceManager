namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>What is typed into the card of a bond, exactly as typed.</summary>
public sealed class BondDraft
{
    public string Name { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string UnitValue { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public string Start { get; set; } = string.Empty;
    public string End { get; set; } = string.Empty;
    public List<BondRateDraft> Rates { get; set; } = [];

    /// <summary>Two drafts with the same text are the same input.</summary>
    public string ToText() =>
        string.Join('\u001f', [Name, Issuer, UnitValue, Currency, Start, End, .. Rates.SelectMany(rate => new[] { rate.LastDay, rate.Percent })]);
}
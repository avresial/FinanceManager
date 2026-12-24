namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>A rate as it is typed. The key keeps the row and its fields together while rows come, go and move.</summary>
public sealed class BondRateDraft(int key, string lastDay, string percent)
{
    public int Key { get; } = key;
    /// <summary>As a date field writes it: 2027-02-28, or empty.</summary>
    public string LastDay { get; set; } = lastDay;
    public string Percent { get; set; } = percent;

    public string LastDaySpot => $"day-{Key}";
    public string PercentSpot => $"percent-{Key}";
}
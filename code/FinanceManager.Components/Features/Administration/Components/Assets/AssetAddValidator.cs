using FinanceManager.Domain.Assets.Dtos;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>
/// Checks the reviewed draft before create. Returns every problem so the card can show them all with the values kept.
/// Mirrors the server's required fields so most mistakes are caught before a request is sent.
/// </summary>
public static class AssetAddValidator
{
    public static IReadOnlyList<AssetAddIssue> Validate(AssetAddDraft draft, IEnumerable<AssetDto> catalog)
    {
        List<AssetAddIssue> issues = [];
        if (string.IsNullOrWhiteSpace(draft.Details.Name)) issues.Add(new("name", "Enter a name."));
        if (draft.Details.TotalExpenseRatio < 0) issues.Add(new("expense", "Expense ratio cannot be negative."));

        if (AssetAddCatalog.FindExisting(draft.Details.Isin, draft.Details.ShareClassFigi, catalog) is not null)
            issues.Add(new("isin", "This asset already exists. Open it to add listings or price sources."));

        var selected = draft.SelectedListings.ToList();
        if (selected.Count == 0)
        {
            issues.Add(new("listings", "Choose at least one listing."));
            return issues;
        }

        foreach (var item in selected)
        {
            var missing = MissingListingFields(item.Listing);
            if (missing.Count > 0)
                issues.Add(new("listing", $"{item.Label}: enter the {string.Join(", ", missing)}.", item.Key));
            else if (item.Listing.PriceMultiplier <= 0m)
                issues.Add(new("listing", $"{item.Label}: the price multiplier must be above zero.", item.Key));
        }

        foreach (var duplicate in selected.Where(x => MissingListingFields(x.Listing).Count == 0)
                     .GroupBy(x => AssetAddNormalizer.ListingKey(x.Listing))
                     .Where(g => g.Count() > 1)
                     .SelectMany(g => g.Skip(1)))
        {
            issues.Add(new("listing", $"{duplicate.Label} is listed twice. Remove one of them.", duplicate.Key));
        }

        if (selected.Count(x => x.Listing.IsPrimaryListing) > 1)
            issues.Add(new("listings", "Choose at most one primary listing."));

        return issues;
    }

    /// <summary>Advisory notes shown beside a valid draft. They never block creation.</summary>
    public static IReadOnlyList<string> Warnings(AssetAddDraft draft)
    {
        List<string> warnings = [];
        if (AssetAddNormalizer.Text(draft.Details.Isin) is null && AssetAddNormalizer.Text(draft.Details.ShareClassFigi) is null && AssetAddNormalizer.Text(draft.Details.CompositeFigi) is null)
            warnings.Add("Add an ISIN or share-class FIGI so the asset can be matched later.");

        foreach (var item in draft.SelectedListings.Where(x => !x.HasSource && MissingListingFields(x.Listing).Count == 0))
            warnings.Add($"{item.Label} has no price source.");

        return warnings;
    }

    public static IReadOnlyList<string> MissingListingFields(AssetListingDto listing)
    {
        List<string> missing = [];
        if (string.IsNullOrWhiteSpace(listing.Ticker)) missing.Add("ticker");
        if (string.IsNullOrWhiteSpace(listing.ExchangeMic)) missing.Add("exchange code");
        if (string.IsNullOrWhiteSpace(listing.ExchangeName)) missing.Add("exchange name");
        if (string.IsNullOrWhiteSpace(listing.TradingCurrency)) missing.Add("currency");
        return missing;
    }
}
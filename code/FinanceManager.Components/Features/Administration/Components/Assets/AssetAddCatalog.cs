using FinanceManager.Domain.Assets.Dtos;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>Finds an asset already in the catalog by its identifiers. The catalog rows carry no listings.</summary>
public static class AssetAddCatalog
{
    public static AssetDto? FindExisting(string? isin, string? shareClassFigi, IEnumerable<AssetDto> catalog)
    {
        var wantedIsin = AssetAddNormalizer.Identifier(isin);
        var wantedFigi = AssetAddNormalizer.Identifier(shareClassFigi);
        if (wantedIsin is null && wantedFigi is null) return null;

        return catalog.FirstOrDefault(x =>
            wantedIsin is not null && AssetAddNormalizer.Identifier(x.Isin) == wantedIsin
            || wantedFigi is not null && AssetAddNormalizer.Identifier(x.ShareClassFigi) == wantedFigi);
    }
}
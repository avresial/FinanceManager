namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>A problem found before create. Listing issues carry the listing key so the card can open that listing.</summary>
public sealed record AssetAddIssue(string Field, string Message, Guid? ListingKey = null);
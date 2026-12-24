namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>Short wording for the reasons the server gives for a listing that needs attention.</summary>
internal static class AssetIssueText
{
    internal static string Short(IEnumerable<string> reasons) => string.Join(" · ", reasons.Select(reason => reason switch
    {
        "Missing trading currency" => "Missing currency",
        "Unclassified asset type" => "Missing type",
        "All enabled symbols failing" => "Sources failing",
        "No enabled symbol" => "No active source",
        "No successful price in 7 days" => "No recent price",
        _ => reason
    }));
}
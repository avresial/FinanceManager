using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Import.Components;

public partial class ImportCompletePanel : ComponentBase
{
    [Parameter] public string Title { get; set; } = "Import complete";
    [Parameter] public string Message { get; set; } = "All entries have been added and any conflicts you flagged were resolved.";
    [Parameter] public EventCallback Clear { get; set; }
}
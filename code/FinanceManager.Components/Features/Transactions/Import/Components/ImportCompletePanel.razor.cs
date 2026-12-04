using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Import.Components;

public partial class ImportCompletePanel : ComponentBase
{
    [Parameter] public string Title { get; set; } = "Import complete";
    [Parameter] public string Message { get; set; } = "All entries have been added and any conflicts you flagged were resolved.";
    [Parameter] public string Icon { get; set; } = Icons.Material.Filled.Check;
    [Parameter] public Color IconColor { get; set; } = Color.Success;
    [Parameter] public EventCallback Clear { get; set; }
}
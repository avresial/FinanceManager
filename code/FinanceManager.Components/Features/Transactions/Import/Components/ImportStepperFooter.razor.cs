using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Import.Components;

public partial class ImportStepperFooter : ComponentBase
{
    /// <summary>During the review: what is left to choose, or what the choices come to. It takes the place of Clear.</summary>
    [Parameter] public string? Status { get; set; }
    [Parameter] public bool DisableClear { get; set; }
    [Parameter] public bool ShowBackAction { get; set; }
    [Parameter] public bool ShowPrimaryAction { get; set; }
    [Parameter] public bool CanContinue { get; set; }
    [Parameter] public string PrimaryLabel { get; set; } = "Continue";
    [Parameter] public EventCallback Clear { get; set; }
    [Parameter] public EventCallback Back { get; set; }
    [Parameter] public EventCallback PrimaryClick { get; set; }
}
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FinanceManager.Components.Features.Transactions.Components;

/// <summary>A tab per currency with its amount and change, for a chart that shows one currency at a time.</summary>
public partial class CurrencyTabs : ComponentBase
{
    private readonly Dictionary<string, ElementReference> _buttons = new(StringComparer.Ordinal);

    [Parameter, EditorRequired] public IReadOnlyList<CurrencyTab> Tabs { get; set; } = [];
    [Parameter, EditorRequired] public string Selected { get; set; } = string.Empty;
    [Parameter] public EventCallback<string> SelectedChanged { get; set; }
    /// <summary>Id of the tab panel the tabs control.</summary>
    [Parameter, EditorRequired] public string PanelId { get; set; } = string.Empty;
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;
    /// <summary>What the change on the tabs is measured against, when it is not the start of the range.</summary>
    [Parameter] public string? Caption { get; set; }

    /// <summary>Id of a currency's tab, for the panel's aria-labelledby.</summary>
    public static string TabId(string panelId, string currency) => $"{panelId}-{currency}";

    private static string ChangeClass(decimal change) => change switch
    {
        > 0 => "fm-currency-change mud-success-text",
        < 0 => "fm-currency-change mud-error-text",
        _ => "fm-currency-change"
    };

    private Task SelectAsync(string currency) => currency == Selected ? Task.CompletedTask : SelectedChanged.InvokeAsync(currency);

    private async Task OnKeyDownAsync(KeyboardEventArgs args)
    {
        if (args.Key is not ("ArrowLeft" or "ArrowRight")) return;
        var currencies = Tabs.Select(tab => tab.Currency).ToList();
        var step = args.Key == "ArrowLeft" ? -1 : 1;
        var currency = currencies[(currencies.IndexOf(Selected) + currencies.Count + step) % currencies.Count];
        if (_buttons.TryGetValue(currency, out var button)) await button.FocusAsync();
        await SelectAsync(currency);
    }
}
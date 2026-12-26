using FinanceManager.Components.Features.Dashboard.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace FinanceManager.Components.Features.Dashboard.Components;

public partial class TransactionLogToolbar : ComponentBase
{
    public static readonly string[] Ranges = ["Month", "1M", "3M", "6M", "YTD"];

    private readonly string _panelId = $"fm-tx-filters-{Guid.NewGuid():N}";
    private ElementReference _anchor;
    private bool _open;
    private MudTextField<string>? _searchField;

    [Parameter] public string? SearchText { get; set; }
    [Parameter] public EventCallback<string?> SearchTextChanged { get; set; }
    [Parameter] public IReadOnlyList<string> Currencies { get; set; } = [];
    [Parameter] public IReadOnlyList<string> Labels { get; set; } = [];
    [Parameter] public TransactionLogFilter Filter { get; set; } = TransactionLogFilter.None;
    [Parameter] public EventCallback<TransactionLogFilter> FilterChanged { get; set; }
    [Parameter] public bool IsMobile { get; set; }
    [Parameter] public int? MatchCount { get; set; }

    private Task SearchNowOnEnterAsync(KeyboardEventArgs args) => args.Key == "Enter" ? SearchNowAsync() : Task.CompletedTask;

    // Validating the field is MudBlazor's public way to apply text that is still waiting out the debounce, and cancel the wait.
    private Task SearchNowAsync() => _searchField?.ValidateAsync() ?? Task.CompletedTask;
}
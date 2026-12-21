using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components;

public partial class TransactionFilterPanel : ComponentBase, IAsyncDisposable
{
    private static readonly (TransactionKind Kind, string Label, string Icon)[] _kinds =
    [
        (TransactionKind.Cash, "Cash", Icons.Material.Outlined.Payments),
        (TransactionKind.Bond, "Bonds", Icons.Material.Outlined.AccountBalance),
        (TransactionKind.Investment, "Investments", Icons.Material.Filled.TrendingUp),
        (TransactionKind.Dividend, "Dividends", Icons.Material.Filled.Percent),
    ];

    private static readonly (TransactionFlow? Direction, string Label, string? Icon, string Hint)[] _directions =
    [
        (null, "All", null, "All directions"),
        (TransactionFlow.In, "In", Icons.Material.Filled.SouthWest, "Money in, bond units added, investment sales, dividends"),
        (TransactionFlow.Out, "Out", Icons.Material.Filled.NorthEast, "Money out, bond units removed, investment purchases"),
    ];

    [Inject] private IJSRuntime Js { get; set; } = default!;

    [Parameter, EditorRequired] public string Id { get; set; } = string.Empty;
    [Parameter] public ElementReference Anchor { get; set; }
    [Parameter] public bool IsMobile { get; set; }
    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter] public IReadOnlyList<string> Currencies { get; set; } = [];
    [Parameter] public IReadOnlyList<string> Labels { get; set; } = [];
    [Parameter] public TransactionLogFilter Filter { get; set; } = TransactionLogFilter.None;
    [Parameter] public EventCallback<TransactionLogFilter> FilterChanged { get; set; }
    [Parameter] public int? MatchCount { get; set; }

    private ElementReference _dialog;
    private IJSObjectReference? _module;
    private Task<IJSObjectReference>? _moduleLoad;
    private DotNetObjectReference<TransactionFilterPanel>? _reference;
    private (bool Open, bool IsMobile) _rendered;
    private bool _disposed;
    private string _labelSearch = string.Empty;
    private IReadOnlyList<string> _labelOptions = [];
    private IReadOnlyList<string> _currencyOptions = [];

    private int DirectionIndex => Array.FindIndex(_directions, option => option.Direction == Filter.Direction);
    private string? DirectionHint => Filter.Direction is TransactionFlow direction && DirectionIndex >= 0
        ? $"{direction}: {char.ToLowerInvariant(_directions[DirectionIndex].Hint[0])}{_directions[DirectionIndex].Hint[1..]}"
        : null;
    private string? MatchCaption => MatchCount is int count ? count == 1 ? "1 entry matches" : $"{count:N0} entries match" : null;
    private bool IsAtLabelLimit => Filter.Labels.Count >= TransactionLogQuery.MaxLabels;

    private IEnumerable<string> VisibleLabels => _labelOptions.Where(label =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(label, _labelSearch.Trim(), CompareOptions.IgnoreCase) >= 0);

    protected override void OnParametersSet()
    {
        if (Open && !_rendered.Open) _labelSearch = string.Empty;

        // Include values from deep links even when current data does not offer them.
        _labelOptions = [.. Labels.Concat(Filter.Labels).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
        _currencyOptions = [.. Currencies.Concat(Filter.Currencies).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var state = (Open, IsMobile);
        if (_rendered == state) return;
        _rendered = state;
        if (!Open)
        {
            if (_module is not null) await _module.InvokeVoidAsync("close", Id);
            return;
        }

        _moduleLoad ??= Js.InvokeAsync<IJSObjectReference>("import",
            "./_content/FinanceManager.Components/Features/Dashboard/Components/TransactionFilterPanel.razor.js").AsTask();
        _module = await _moduleLoad;
        if (_disposed || _rendered != state || _module is null) return;
        _reference ??= DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("open", _dialog, Anchor, IsMobile, _reference);
    }

    [JSInvokable]
    public Task CloseFromBrowserAsync() => OnClose.InvokeAsync();

    private static string Pressed(bool value) => value ? "true" : "false";
    private static string SelectionCaption(int count) => count == 0 ? "· Any" : $"· {count} selected";
    private bool HasCurrency(string currency) => Filter.Currencies.Contains(currency, StringComparer.OrdinalIgnoreCase);
    private bool HasLabel(string label) => Filter.Labels.Contains(label, StringComparer.OrdinalIgnoreCase);

    private Task SetDirection(TransactionFlow? direction) =>
        direction == Filter.Direction ? Task.CompletedTask : FilterChanged.InvokeAsync(Filter with { Direction = direction });

    private Task ToggleKind(TransactionKind kind) =>
        FilterChanged.InvokeAsync(Filter with
        {
            Kinds = Filter.Kinds.Contains(kind) ? [.. Filter.Kinds.Where(value => value != kind)] : [.. Filter.Kinds.Append(kind).Order()]
        });

    private Task ToggleCurrency(string currency) =>
        FilterChanged.InvokeAsync(Filter with
        {
            Currencies = HasCurrency(currency)
                ? [.. Filter.Currencies.Where(value => !value.Equals(currency, StringComparison.OrdinalIgnoreCase))]
                : [.. Filter.Currencies, currency]
        });

    private Task ToggleLabel(string label)
    {
        if (HasLabel(label))
            return FilterChanged.InvokeAsync(Filter with { Labels = [.. Filter.Labels.Where(value => !value.Equals(label, StringComparison.OrdinalIgnoreCase))] });

        return IsAtLabelLimit ? Task.CompletedTask : FilterChanged.InvokeAsync(Filter with { Labels = [.. Filter.Labels, label] });
    }

    private Task ClearAllAsync()
    {
        _labelSearch = string.Empty;
        return FilterChanged.InvokeAsync(TransactionLogFilter.None);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        try
        {
            if (_moduleLoad is not null && await _moduleLoad is IJSObjectReference module)
            {
                await module.InvokeVoidAsync("close", Id, false);
                await module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException) { }
        finally
        {
            _reference?.Dispose();
        }
    }
}

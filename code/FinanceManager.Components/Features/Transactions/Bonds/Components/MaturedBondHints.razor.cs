using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Transactions.Bonds.Components;

public partial class MaturedBondHints : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyList<MaturedBondHoldingDto> _holdings = [];

    [Inject] public required BondTransactionsHttpClient Client { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }
    [Inject] public required ILogger<MaturedBondHints> Logger { get; set; }
    [Parameter, EditorRequired] public EventCallback<MaturedBondHoldingDto> OnRedeem { get; set; }
    /// <summary>False hides the hints but keeps them loaded, so they come back at once.</summary>
    [Parameter] public bool Visible { get; set; } = true;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            var holdings = await Client.GetMaturedHoldingsAsync(_lifetime.Token);
            // UTC can be a day ahead of the browser. The posting form accepts dates through local today.
            var today = DateOnly.FromDateTime(DateTimeProvider.UtcNow.ToLocalTime());
            _holdings = [.. holdings.Where(holding => holding.MaturityDate <= today)];
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load matured bond holdings for the transactions page.");
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Contracts.Transactions.Bonds;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Transactions.Bonds.Components;

public partial class MaturedBondHints : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyList<MaturedBondHoldingDto> _holdings = [];

    [Inject] public required BondTransactionsHttpClient Client { get; set; }
    [Inject] public required ILogger<MaturedBondHints> Logger { get; set; }
    [Parameter, EditorRequired] public EventCallback<MaturedBondHoldingDto> OnRedeem { get; set; }

    protected override async Task OnInitializedAsync()
    {
        try
        {
            _holdings = await Client.GetMaturedHoldingsAsync(_lifetime.Token);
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
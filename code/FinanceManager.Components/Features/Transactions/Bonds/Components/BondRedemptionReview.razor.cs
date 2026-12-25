using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Transactions.Bonds;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Bonds.Components;

public partial class BondRedemptionReview : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyList<BondRedemptionCandidateDto> _candidates = [];
    private BondRedemptionCandidateDto? _selected;
    private bool _open;
    private bool _busy;
    private string? _error;

    [Inject] public required BondTransactionsHttpClient Client { get; set; }
    [Inject] public required ILogger<BondRedemptionReview> Logger { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Parameter, EditorRequired] public EventCallback OnSaved { get; set; }

    private async Task ToggleAsync()
    {
        if (_busy) return;
        _open = !_open;
        if (_open) await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        _selected = null;
        _error = null;
        _candidates = [];
        try
        {
            _candidates = await Client.GetRedemptionCandidatesAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load the bond balance review.");
            _error = "Couldn't check bond balances. Please try again.";
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ConfirmAsync()
    {
        if (_busy || _selected is not { } sale) return;
        _busy = true;
        try
        {
            if (!await Client.ConfirmFullRedemptionAsync(sale, _lifetime.Token))
            {
                _error = "The position has changed. Reload and review the current sale.";
                return;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to confirm the bond redemption.");
            _error = "Couldn't verify the correction. Reload to check the current balance.";
            return;
        }
        finally
        {
            _selected = null;
            _candidates = [];
            _busy = false;
        }

        _open = false;
        Messages.Show($"Updated the final sale of {sale.Name}.");
        await OnSaved.InvokeAsync();
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
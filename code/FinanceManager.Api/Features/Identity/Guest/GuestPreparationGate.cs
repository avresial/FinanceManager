using Microsoft.Extensions.Options;

namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>Bounds how many demo sessions are seeded at the same time.</summary>
public sealed class GuestPreparationGate(IOptions<GuestSessionOptions> options, TimeProvider timeProvider) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(options.Value.MaxConcurrentPreparations);

    public async Task<bool> TryEnter(CancellationToken cancellationToken)
    {
        if (_slots.Wait(0, cancellationToken)) return true;

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.PreparationWaitSeconds), timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            await _slots.WaitAsync(linked.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Exit() => _slots.Release();

    public void Dispose() => _slots.Dispose();
}
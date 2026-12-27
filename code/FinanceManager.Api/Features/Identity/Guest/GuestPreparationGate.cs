using Microsoft.Extensions.Options;

namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>Bounds how many demo sessions are seeded at the same time.</summary>
public sealed class GuestPreparationGate(IOptions<GuestSessionOptions> options) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(options.Value.MaxConcurrentPreparations);

    public Task<bool> TryEnter(CancellationToken cancellationToken) =>
        _slots.WaitAsync(TimeSpan.FromSeconds(options.Value.PreparationWaitSeconds), cancellationToken);

    public void Exit() => _slots.Release();

    public void Dispose() => _slots.Dispose();
}
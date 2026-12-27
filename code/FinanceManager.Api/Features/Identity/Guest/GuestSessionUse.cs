namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>Releases a session use once, however often it is disposed.</summary>
internal sealed class GuestSessionUse(Action release) : IDisposable
{
    private Action? _release = release;

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
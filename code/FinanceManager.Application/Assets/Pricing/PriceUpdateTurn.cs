namespace FinanceManager.Application.Assets.Pricing;

/// <summary>
/// Lets the price updates that walk through many listings take turns in this process, so that they do not use up the
/// limits of a source at the same time. Waiting updates get their turn in the order in which they asked.
/// </summary>
public sealed class PriceUpdateTurn
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    public bool IsTaken => _turn.CurrentCount == 0;

    public async Task RunAsync(Func<Task> update, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            await update();
        }
        finally
        {
            _turn.Release();
        }
    }
}
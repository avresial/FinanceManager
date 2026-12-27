namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

/// <summary>The real clock, which a test can move forward.</summary>
internal sealed class ShiftableClock : TimeProvider
{
    public TimeSpan Ahead { get; set; }

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Ahead;
}
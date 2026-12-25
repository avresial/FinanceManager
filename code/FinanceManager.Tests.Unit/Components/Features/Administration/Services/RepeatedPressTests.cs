using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Services;

[Trait("Category", "Unit")]
public class RepeatedPressTests
{
    private static readonly AiPress _upAlpha = new(AiPressKind.MoveUp, "P", new("P", "alpha"));
    private static readonly AiPress _upBeta = new(AiPressKind.MoveUp, "P", new("P", "beta"));
    private static readonly AiPress _removeAlpha = new(AiPressKind.RemoveFromOrder, "P", new("P", "alpha"));
    private static readonly AiPress _removeBeta = new(AiPressKind.RemoveFromOrder, "P", new("P", "beta"));

    private readonly ManualTimeProvider _clock = new();
    private readonly RepeatedPress _press;

    public RepeatedPressTests() => _press = new(_clock);

    [Fact]
    public void Move_ClickedAgainInTheSameSpot_MovesTheSameModel()
    {
        _press.Resolve(_upAlpha, Click());
        _clock.Advance(1400);
        Assert.Equal(_upAlpha, _press.Resolve(_upBeta, Click(x: 105, y: 105)));
        // Each repeat starts the time again, and a click between two buttons still counts.
        _clock.Advance(1400);
        Assert.Equal(_upAlpha, _press.Resolve(null, Click()));
    }

    [Theory]
    [InlineData(1600, 100, 0)]
    [InlineData(100, 109, 0)]
    [InlineData(100, 100, 9)]
    public void Move_LaterOrElsewhereOrAfterScrolling_TakesTheButtonUnderThePointer(int wait, double x, double scroll)
    {
        _press.Resolve(_upAlpha, Click());
        _clock.Advance(wait);

        Assert.Equal(_upBeta, _press.Resolve(_upBeta, Click(x, scroll: scroll)));
    }

    [Fact]
    public void Remove_ClickedAgain_IsIgnoredUntilTheTimeSinceTheRemovalIsOver()
    {
        Assert.Equal(_removeAlpha, _press.Resolve(_removeAlpha, Click()));
        _clock.Advance(800);
        Assert.Null(_press.Resolve(_removeBeta, Click(scroll: 40)));
        // 1.6 s after the removal, but only 0.8 s after the ignored click.
        _clock.Advance(800);
        Assert.Equal(_removeBeta, _press.Resolve(_removeBeta, Click()));
    }

    [Fact]
    public void Undo_UnderTheFingerRightAfterARemoval_IsIgnored()
    {
        _press.Resolve(_removeAlpha, Click());

        Assert.Null(_press.Resolve(new(AiPressKind.OpenAddForm), Click()));
        Assert.NotNull(_press.Resolve(new(AiPressKind.OpenAddForm), Click(x: 200)));
    }

    [Fact]
    public void Keyboard_AlwaysPressesTheFocusedButton()
    {
        _press.Resolve(_removeAlpha, Click());

        Assert.Equal(_removeBeta, _press.Resolve(_removeBeta, new MouseEventArgs { Detail = 0, ClientX = 100, ClientY = 100, PageY = 100 }));
        // It also ends what a pointer started.
        Assert.Equal(_upBeta, _press.Resolve(_upBeta, Click()));
    }

    [Fact]
    public void Reset_EndsTheRepeat()
    {
        _press.Resolve(_upAlpha, Click());
        _press.Reset();

        Assert.Equal(_upBeta, _press.Resolve(_upBeta, Click()));
    }

    private static MouseEventArgs Click(double x = 100, double y = 100, double scroll = 0) =>
        new() { Detail = 1, ClientX = x, ClientY = y, PageY = y + scroll };
}
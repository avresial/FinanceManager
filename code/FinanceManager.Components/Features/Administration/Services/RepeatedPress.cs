using FinanceManager.Components.Features.Administration.Models;
using Microsoft.AspNetCore.Components.Web;

namespace FinanceManager.Components.Features.Administration.Services;

/// <summary>
/// Decides what a click means when the page moved under the pointer. A click soon after the last one and in the same
/// spot belongs to the same model: it moves that model again, or does nothing after a removal. Everything else that
/// happens in between ends this.
/// </summary>
public sealed class RepeatedPress(TimeProvider clock)
{
    private static readonly TimeSpan _window = TimeSpan.FromSeconds(1.5);
    private const double _reach = 8;

    private AiPress? _last;
    private long _at;
    private double _x;
    private double _y;
    private double _scroll;

    /// <summary>Returns the press to act on, or null when there is nothing to do.</summary>
    /// <param name="pressed">The button under the pointer; null when the click hit none.</param>
    public AiPress? Resolve(AiPress? pressed, MouseEventArgs click)
    {
        // The browser counts pointer clicks from 1. The keyboard presses exactly the button that has the focus.
        var byPointer = click.Detail > 0;
        if (byPointer && _last is AiPress last && IsRepeat(last, click))
        {
            // The window of a removal keeps counting from the removal itself, so ignored clicks cannot stretch it.
            if (last.Removes) return null;
            Remember(last, click);
            return last;
        }

        _last = null;
        if (byPointer && pressed is { Repeats: true } or { Removes: true })
            Remember(pressed, click);
        return pressed;
    }

    public void Reset() => _last = null;

    // A removed row can shorten the page and scroll it by itself, so scrolling only counts after a move.
    private bool IsRepeat(AiPress last, MouseEventArgs click) =>
        clock.GetElapsedTime(_at) <= _window
        && Math.Sqrt(Math.Pow(click.ClientX - _x, 2) + Math.Pow(click.ClientY - _y, 2)) <= _reach
        && (last.Removes || Math.Abs(ScrollOf(click) - _scroll) <= _reach);

    private void Remember(AiPress press, MouseEventArgs click)
    {
        _last = press;
        _at = clock.GetTimestamp();
        _x = click.ClientX;
        _y = click.ClientY;
        _scroll = ScrollOf(click);
    }

    private static double ScrollOf(MouseEventArgs click) => click.PageY - click.ClientY;
}
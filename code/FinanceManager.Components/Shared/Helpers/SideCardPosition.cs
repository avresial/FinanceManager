namespace FinanceManager.Components.Shared.Helpers;

/// <summary>
/// Centers a page's list until its side card first opens. The list then stays beside the card's column.
/// Pages that open their first card by themselves do not use it, because their list would move on every load.
/// </summary>
public sealed class SideCardPosition
{
    private bool _wasOpened;

    public string? CssClass(bool isCardOpen)
    {
        _wasOpened |= isCardOpen;
        return _wasOpened ? null : "fm-content-position--centered";
    }
}
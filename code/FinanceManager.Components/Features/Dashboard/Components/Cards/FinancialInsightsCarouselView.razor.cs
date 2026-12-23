using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Insights.Entities;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

public partial class FinancialInsightsCarouselView : IDisposable
{
    private List<FinancialInsight> _insights = [];
    private int _currentIndex;
    // Only a change of slide fades in; the first slide and refreshed insights show at once.
    private bool _hasMoved;
    private bool _isPaused;
    private Timer? _advanceTimer;

    private const int _dwellMs = 6000;

    [Parameter] public string Height { get; set; } = "300px";
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public bool HasError { get; set; }
    [Parameter] public EventCallback OnRetry { get; set; }
    [Parameter] public List<FinancialInsight> Insights { get; set; } = [];

    private FinancialInsight? CurrentInsight =>
        _insights.Count > 0 ? _insights[Math.Min(_currentIndex, _insights.Count - 1)] : null;

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(_insights, Insights))
            return;

        _insights = Insights;
        _currentIndex = 0;
        _hasMoved = false;
        StartAutoAdvance();
    }

    private void GoPrevious()
    {
        if (_insights.Count <= 1) return;
        _currentIndex = (_currentIndex - 1 + _insights.Count) % _insights.Count;
        _hasMoved = true;
        StartAutoAdvance();
    }

    private void GoNext()
    {
        if (_insights.Count <= 1) return;
        _currentIndex = (_currentIndex + 1) % _insights.Count;
        _hasMoved = true;
        StartAutoAdvance();
    }

    private void OnMouseEnter() { _isPaused = true; StopAutoAdvance(); }
    private void OnMouseLeave() { _isPaused = false; StartAutoAdvance(); }
    private void OnFocusIn() { _isPaused = true; StopAutoAdvance(); }
    private void OnFocusOut() { _isPaused = false; StartAutoAdvance(); }

    private void StartAutoAdvance()
    {
        StopAutoAdvance();
        if (_insights.Count <= 1 || _isPaused) return;
        _advanceTimer = new Timer(OnAutoAdvance, null, _dwellMs, Timeout.Infinite);
    }

    private void StopAutoAdvance()
    {
        _advanceTimer?.Dispose();
        _advanceTimer = null;
    }

    private void OnAutoAdvance(object? _) =>
        InvokeAsync(() =>
        {
            // The insights list can be swapped for an empty one between the timer firing and this
            // callback running on the renderer's sync context; bail out instead of dividing by zero.
            if (_insights.Count <= 1)
            {
                StopAutoAdvance();
                return;
            }
            _currentIndex = (_currentIndex + 1) % _insights.Count;
            _hasMoved = true;
            StartAutoAdvance();
            StateHasChanged();
        });

    private static string GetRelativeTime(DateTime createdAt)
    {
        var elapsed = DateTime.UtcNow - createdAt.ToUniversalTime();
        if (elapsed.TotalMinutes < 1) return "just now";
        if (elapsed.TotalHours < 1) return $"{(int)elapsed.TotalMinutes}m ago";
        if (elapsed.TotalHours < 24) return $"{(int)elapsed.TotalHours}h ago";
        if (elapsed.TotalDays < 7) return $"{(int)elapsed.TotalDays}d ago";
        return $"{(int)(elapsed.TotalDays / 7)}w ago";
    }

    private static IEnumerable<string> GetTags(string tags) =>
        tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public void Dispose() => StopAutoAdvance();
}
using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Components.Features.TransactionRules.Models;
using FinanceManager.Domain.TransactionRules;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.TransactionRules.Components;

/// <summary>
/// What the saved rules do to one example. It answers by itself while somebody types, and again after every change of the rules.
/// The last answer stays until the next one is there.
/// </summary>
public partial class RuleExample : ComponentBase, IDisposable
{
    private static readonly TimeSpan _pause = TimeSpan.FromMilliseconds(300);

    private TransactionRuleEngineResult? _answer;
    private bool _isInvalid;
    private bool _isAsking;
    private bool _hasFailed;
    private int? _askedVersion;
    private CancellationTokenSource? _asking;

    [Parameter, EditorRequired] public ExampleTransaction Example { get; set; } = default!;
    /// <summary>Another number means that the rules have changed.</summary>
    [Parameter, EditorRequired] public int RulesVersion { get; set; }
    /// <summary>Asks the server. Null when it gave no answer.</summary>
    [Parameter, EditorRequired] public Func<TransactionRulePreviewFacts, CancellationToken, Task<TransactionRuleEngineResult?>> Ask { get; set; } = default!;

    [Inject] public required TimeProvider Clock { get; set; }

    protected override Task OnParametersSetAsync()
    {
        if (_askedVersion == RulesVersion) return Task.CompletedTask;
        _askedVersion = RulesVersion;
        return AskAsync();
    }

    private Task TypeAsync(Action change)
    {
        change();
        return AskAsync(_pause);
    }

    private Task AskAsync() => AskAsync(TimeSpan.Zero);

    // Only the last question counts, so each one gives up the one before it.
    private async Task AskAsync(TimeSpan pause)
    {
        _asking?.Cancel();
        _asking?.Dispose();
        _asking = null;
        _isAsking = false;
        _isInvalid = Example.ToFacts() is null;
        if (Example.ToFacts() is not TransactionRulePreviewFacts facts)
        {
            // An answer beside an amount that is none would belong to something else.
            _answer = null;
            _hasFailed = false;
            return;
        }

        var asking = _asking = new();
        _isAsking = true;
        var token = asking.Token;
        try
        {
            if (pause > TimeSpan.Zero) await Task.Delay(pause, Clock, token);
            var answer = await Ask(facts, token);
            if (token.IsCancellationRequested) return;
            _hasFailed = answer is null;
            _answer = answer;
            _isAsking = false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Another question took its place, or the card is closed.
        }
    }

    private static string ToText(ChangeEventArgs args) => args.Value?.ToString() ?? string.Empty;

    private static bool IsHit(TransactionRuleOutcome outcome) =>
        outcome.Status is TransactionRuleOutcomeStatus.Applied or TransactionRuleOutcomeStatus.StoppedProcessing;

    public void Dispose()
    {
        _asking?.Cancel();
        _asking?.Dispose();
        _asking = null;
    }
}
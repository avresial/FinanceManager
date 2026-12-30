using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.TransactionRules.HttpClients;
using FinanceManager.Components.Features.TransactionRules.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.TransactionRules;
using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.TransactionRules.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Globalization;
using System.Text.Json;

namespace FinanceManager.Components.Features.TransactionRules.Components;

/// <summary>
/// The rules in the order they run and, beside or above them, one card: a rule, a new rule, an example transaction or the run
/// on saved transactions. The address says what is open (<c>?rule=</c> an id, <c>new</c>, <c>try</c> or <c>run</c>), so Back
/// closes the card. Nothing in the list may move for that.
/// </summary>
public partial class TransactionRulesPage : ComponentBase, IAsyncDisposable
{
    private const string _route = "TransactionRules";
    private const string _new = "new";
    private const string _try = "try";
    private const string _run = "run";
    // Kept with the history entry of a card that was opened from the list: Back leads to the list.
    private const string _openedFromList = "opened-from-list";
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(30);

    private readonly SideCardPosition _sideCard = new();
    private ElementReference _root;
    private DotNetObjectReference<TransactionRulesPage>? _self;
    private IJSObjectReference? _script;
    private bool _isAttaching;
    private bool _isDisposed;
    private int _signedIn;

    // As the page shows them, also while a change is on its way. Deleted rules keep their place, so Undo brings them back there.
    private List<TransactionRuleDto>? _rules;
    private List<Guid> _savedOrder = [];
    private int _orderVersion;
    // An order that got no answer may have been saved all the same.
    private bool _isSavedOrderUnsure;
    // Counts the changes of the rules, those that are still on their way too.
    private int _rulesVersion;
    private int _deletedCount;
    private bool _isLoading;
    private bool _hasLoadError;
    private bool _isRunning;
    private string? _runResult;
    // The message with the Undo of the rule deleted last.
    private StatusMessage? _lastDelete;
    private readonly HashSet<Guid> _busy = [];
    // Changes reach the server one after another, in the order they were made.
    private Task _changes = Task.CompletedTask;
    private List<string>? _labels;
    private readonly ExampleTransaction _example = new();

    // What the address says is open, and what the card shows until it has slid out.
    private string? _openKey;
    private Guid? _openId;
    private string? _shownKey;
    private TransactionRuleDto? _shown;
    private RuleCard? _card;
    // Every opening gets a card of its own.
    private int _session;
    private bool _isClosing;
    private string? _focusAfterClosing;

    // What the script does once the page shows the change.
    private readonly Queue<(string Function, object?[] Args)> _afterRender = [];

    [SupplyParameterFromQuery(Name = "rule")] public string? Rule { get; set; }

    [Inject] public required TransactionRuleHttpClient HttpClient { get; set; }
    [Inject] public required FinancialLabelHttpClient LabelClient { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required ILogger<TransactionRulesPage> Logger { get; set; }

    private List<TransactionRuleDto> Rules => [.. (_rules ?? []).Where(rule => !IsDeleted(rule.Id))];

    // The page is gone, or belongs to somebody who is not signed in any more.
    private bool IsLeft => _isDisposed || _signedIn != Messages.Session;

    private bool HasTools => Rules.Count > 0 || _rules is null && !_hasLoadError;

    private string Heading => _shownKey switch
    {
        _new => "New rule",
        _try => "Try a transaction",
        _run => "Run on saved transactions",
        // A deleted rule stays in the card while it slides out.
        _ => Rules.FindIndex(rule => rule.Id == _shown?.Id) is >= 0 and int place ? $"Rule {place + 1}" : "Rule",
    };

    protected override Task OnInitializedAsync()
    {
        _signedIn = Messages.Session;
        Messages.Changed += OnMessagesChanged;
        return LoadAsync();
    }

    // A rule disappears when it is deleted and comes back after Undo, or when the server refuses it.
    private void OnMessagesChanged()
    {
        if (_isDisposed) return;
        _ = InvokeAsync(() =>
        {
            var deleted = _rules?.Count(rule => IsDeleted(rule.Id)) ?? 0;
            if (deleted != _deletedCount) _rulesVersion++;
            _deletedCount = deleted;
            TellRunResult();
            StateHasChanged();
        });
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_isAttaching && _script is null) return;
        if (!_isAttaching)
        {
            _isAttaching = true;
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/TransactionRules/Components/TransactionRulesPage.razor.js");
            if (module is null || _isDisposed) return;
            _self = DotNetObjectReference.Create(this);
            _script = await module.InvokeAsync<IJSObjectReference>("attach", _root, _self);
            // The page was left while the script attached itself.
            if (_isDisposed) await DetachAsync();
        }

        while (!_isDisposed && _script is not null && _afterRender.TryDequeue(out var call)) await _script.InvokeVoidAsync(call.Function, call.Args);
    }

    private void AfterRender(string function, params object?[] args)
    {
        if (_isDisposed) return;
        _afterRender.Enqueue((function, args));
        StateHasChanged();
    }

    // ---- Reading

    private Task LoadAsync() => LoadAsync(isQuiet: false);

    // Quietly after a change that failed: the user has been told already.
    private async Task LoadAsync(bool isQuiet)
    {
        if (_isLoading || _isDisposed) return;
        _isLoading = true;
        _hasLoadError = false;
        List<TransactionRuleDto>? rules;
        int version;
        do
        {
            await WaitForChangesAsync();
            if (IsLeft) return;
            version = _rulesVersion;
            rules = null;
            try
            {
                using CancellationTokenSource patience = new(_patience);
                rules = [.. (await HttpClient.GetAsync(patience.Token)).OrderBy(rule => rule.Order)];
            }
            catch (Exception ex) when (IsLostAnswer(ex))
            {
                Logger.LogWarning(ex, "Failed to load the transaction rules");
            }

            if (IsLeft) return;
        }
        // What was changed in the meantime is newer than this answer, so it is asked for again.
        while (rules is not null && version != _rulesVersion);

        _isLoading = false;
        if (rules is null)
        {
            if (_rules is null) _hasLoadError = true;
            else if (!isQuiet) Messages.ShowError("Couldn’t refresh the rules.", () => InvokeAsync(RefreshAsync), _route);
            return;
        }

        Messages.Settle(_route);
        Keep(rules);
    }

    private async Task RefreshAsync()
    {
        await LoadAsync();
        if (!_isDisposed) StateHasChanged();
    }

    private void Keep(List<TransactionRuleDto> rules)
    {
        var before = _rules?.Find(rule => rule.Id == _openId);
        // A row that is being dragged keeps its place.
        List<Guid>? dragged = _rules is null || IsOrderSaved() ? null : [.. _rules.Select(rule => rule.Id)];
        _rules = dragged is null ? rules : InOrderOf(dragged, rules);
        _savedOrder = [.. rules.Select(rule => rule.Id)];
        _isSavedOrderUnsure = false;
        _rulesVersion++;
        ShowAddress();

        // The open rule was changed or deleted elsewhere. What is typed stays, also when saving it will be refused.
        if (before is null || _openId != before.Id || _card is { IsDirty: true } or { IsBusy: true }) return;
        var now = Rules.Find(rule => rule.Id == before.Id);
        if (now is null) Navigation.NavigateTo(_route, replace: true);
        else if (Content(now) != Content(before)) StartCard(now);

        // Only what the card shows.
        static string Content(TransactionRuleDto rule) => JsonSerializer.Serialize(rule with { IsEnabled = true, Order = 0, UpdatedAt = null });
    }

    private async Task LoadLabelsAsync()
    {
        try
        {
            var count = await LabelClient.GetCount();
            _labels = count == 0 ? [] : [.. (await LabelClient.Get(0, count)).Select(label => label.Name).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (IsLostAnswer(ex))
        {
            // Names can still be typed, and the server checks them.
            Logger.LogWarning(ex, "Failed to load the labels");
        }

        if (!_isDisposed) StateHasChanged();
    }

    private static bool IsLostAnswer(Exception ex) => ex is HttpRequestException or OperationCanceledException or JsonException;

    // ---- Changing

    private TransactionRuleDto? Find(Guid id) => _rules?.Find(rule => rule.Id == id);

    private bool IsDeleted(Guid id) => Messages.IsDeleted(KeyOf(id));

    private static object KeyOf(Guid id) => ("rule", id);

    private void Replace(TransactionRuleDto rule)
    {
        if (_rules?.FindIndex(x => x.Id == rule.Id) is >= 0 and int place) _rules[place] = rule;
        _rulesVersion++;
    }

    // Another change can be made during the wait.
    private async Task WaitForChangesAsync()
    {
        while (!_changes.IsCompleted) await _changes;
    }

    // The change must not throw: the next ones wait for it.
    private Task InOrderAsync(Func<CancellationToken, Task> change)
    {
        _rulesVersion++;
        return _changes = SendAsync(_changes);

        async Task SendAsync(Task previous)
        {
            await previous;
            // It would be sent with the sign-in of whoever is there now.
            if (_signedIn != Messages.Session) return;
            using CancellationTokenSource patience = new(_patience);
            await change(patience.Token);
        }
    }

    private async Task<bool> TrySendAsync(Func<Task<bool>> send)
    {
        try
        {
            return await send();
        }
        catch (Exception ex) when (IsLostAnswer(ex))
        {
            Logger.LogWarning(ex, "Failed to change the transaction rules");
            return false;
        }
    }

    private Task ToggleAsync(TransactionRuleDto rule) => SetEnabledAsync(rule.Id, !rule.IsEnabled);

    private async Task SetEnabledAsync(Guid id, bool isOn, bool isUndo = false)
    {
        if (Find(id) is not TransactionRuleDto rule || rule.IsEnabled == isOn || !_busy.Add(id)) return;
        Replace(rule with { IsEnabled = isOn });
        var isDone = false;
        var lastDelete = _lastDelete;
        await InOrderAsync(async token =>
        {
            isDone = await TrySendAsync(() => HttpClient.SetEnabledAsync(id, isOn, token));
            if (!isDone && Find(id) is TransactionRuleDto now) Replace(now with { IsEnabled = !isOn });
            _busy.Remove(id);
        });

        if (IsLeft) return;
        var about = ("rule-switch", id);
        if (isDone)
        {
            Messages.Settle(about);
            // The Undo of a rule deleted since then is worth more than this news.
            if (_lastDelete != lastDelete && Messages.Current == _lastDelete) return;
            var text = isOn && rule.Conditions.Count == 0 ? ChangesEverything(rule) : $"{rule.Name} turned {(isOn ? "on" : "off")}.";
            Messages.Show(text, isUndo ? null : () => InvokeAsync(() => SetEnabledAsync(id, !isOn, isUndo: true)));
            return;
        }

        if (!IsDeleted(id)) Messages.ShowError($"Couldn’t turn {rule.Name} {(isOn ? "on" : "off")}.", () => InvokeAsync(() => SetEnabledAsync(id, isOn, isUndo)), about);
        await LoadAsync(isQuiet: true);
    }

    // Without conditions, which is easy to overlook.
    private static string ChangesEverything(TransactionRuleDto rule) => $"{rule.Name} now changes every new transaction.";

    // While a row is dragged this only changes what is shown.
    private void Place((Guid Id, Guid TargetId) move)
    {
        if (_rules is null || Find(move.Id) is not TransactionRuleDto rule || _rules.FindIndex(x => x.Id == move.TargetId) is not (>= 0 and int target)) return;
        _rules.Remove(rule);
        _rules.Insert(target, rule);
    }

    private async Task SaveOrderAsync()
    {
        // While another order is on its way, the saved one is about to change.
        if (IsOrderSaved() && _changes.IsCompleted) return;
        var version = ++_orderVersion;
        var isDone = true;
        await InOrderAsync(async token =>
        {
            // After several quick moves only the last order is sent.
            if (version != _orderVersion) return;
            // The server wants every rule it has, so a deleted one is settled first; it may also turn out to stay.
            // Another one can be deleted meanwhile.
            List<Guid> order;
            do
            {
                order = [.. Rules.Select(rule => rule.Id)];
                await Messages.SendDeletesAsync();
                if (_signedIn != Messages.Session || version != _orderVersion) return;
            }
            while (!order.SequenceEqual(Rules.Select(rule => rule.Id)));

            if (IsOrderSaved() && !_isSavedOrderUnsure) return;
            isDone = await TrySendAsync(async () => await HttpClient.ReorderAsync(order, token) is not null);
            _isSavedOrderUnsure = !isDone;
            if (isDone) _savedOrder = order;
            else if (version == _orderVersion)
            {
                _rules = InOrderOf(_savedOrder, _rules!);
                _rulesVersion++;
            }
        });

        if (isDone || IsLeft || version != _orderVersion) return;
        Messages.ShowError("Couldn’t save the order.");
        await LoadAsync(isQuiet: true);
    }

    private static List<TransactionRuleDto> InOrderOf(List<Guid> order, List<TransactionRuleDto> rules) =>
        [.. rules.OrderBy(rule => order.IndexOf(rule.Id) is >= 0 and int place ? place : int.MaxValue)];

    private bool IsOrderSaved() => _savedOrder.Where(id => !IsDeleted(id)).SequenceEqual(Rules.Select(rule => rule.Id));

    private async Task<string?> SaveAsync(TransactionRuleDto? rule, TransactionRuleDraft draft)
    {
        string? problem = null;
        var isLost = false;
        TransactionRuleDto? created = null;
        await InOrderAsync(async token =>
        {
            try
            {
                // Whether it is on is not part of the form, and can have changed since that was opened.
                var saved = rule is null
                    ? await HttpClient.CreateAsync(draft.ToCreateCommand(), token)
                    : await HttpClient.UpdateAsync(rule.Id, draft.ToUpdateCommand((Find(rule.Id) ?? rule).IsEnabled), token);
                if (saved is null) problem = "Couldn’t save the rule. Try again.";
                else if (rule is null) AddCreated(created = saved);
                else Replace(saved with { IsEnabled = (Find(rule.Id) ?? saved).IsEnabled });
            }
            catch (TransactionRuleRefusedException ex)
            {
                problem = ex.Message;
            }
            catch (Exception ex) when (IsLostAnswer(ex))
            {
                Logger.LogWarning(ex, "Failed to save a transaction rule");
                problem = rule is null ? "No answer from the server. Look for the rule in the list before you try again." : "No answer from the server. Try again.";
                isLost = true;
            }
        });

        if (IsLeft) return problem;
        if (isLost) _ = InvokeAsync(ReloadQuietlyAsync);
        if (problem is null)
        {
            if (created is { Conditions.Count: 0 }) Messages.Show(ChangesEverything(created), () => InvokeAsync(() => SetEnabledAsync(created.Id, false, isUndo: true)));
            else Messages.Show(rule is null ? "Rule created." : "Rule saved.");
        }

        return problem;
    }

    private async Task ReloadQuietlyAsync()
    {
        await LoadAsync(isQuiet: true);
        if (!_isDisposed) StateHasChanged();
    }

    // The server puts it last, too.
    private void AddCreated(TransactionRuleDto rule)
    {
        _rules?.Add(rule);
        _savedOrder.Add(rule.Id);
        _rulesVersion++;
        _focusAfterClosing = $"rule-{rule.Id}";
    }

    private Task DeleteAsync()
    {
        if (_shown is not TransactionRuleDto rule || _card is not { IsBusy: false } card) return Task.CompletedTask;
        card.Discard();
        var place = Rules.FindIndex(x => x.Id == rule.Id);
        var client = HttpClient;
        Messages.Delete(KeyOf(rule.Id), (Find(rule.Id) ?? rule).Name, async () =>
        {
            using CancellationTokenSource patience = new(_patience);
            return await client.DeleteAsync(rule.Id, patience.Token) ? null : "The server refused it.";
        });
        _lastDelete = Messages.Current;
        if (Rules.Count > 0) _focusAfterClosing = $"rule-{Rules[Math.Clamp(place, 0, Rules.Count - 1)].Id}";
        return CloseAsync();
    }

    // ---- Trying and running

    private async Task<TransactionRuleEngineResult?> AskAsync(TransactionRulePreviewFacts facts, CancellationToken cancellationToken)
    {
        // The answer has to be about the rules as the page shows them.
        await WaitForChangesAsync();
        // Nobody wants this answer any more, so no Undo has to end for it.
        cancellationToken.ThrowIfCancellationRequested();
        if (IsLeft) return null;
        await Messages.SendDeletesAsync();
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(_patience);
        try
        {
            return await HttpClient.PreviewAsync(facts, patience.Token);
        }
        catch (Exception ex) when (IsLostAnswer(ex) && !cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(ex, "Failed to try the transaction rules");
            return null;
        }
    }

    private async Task RunAsync()
    {
        if (_isRunning) return;
        _isRunning = true;
        TransactionRuleApplyResultDto? result = null;
        var problem = "Couldn’t run the rules.";
        var confirmed = RulesInUse();
        try
        {
            await WaitForChangesAsync();
            // A rule the user has deleted must not run, and nothing on the transactions of somebody else.
            if (!await Messages.SendDeletesAsync() || _signedIn != Messages.Session) problem = null;
            // A change that was still on its way has failed, so other rules would run than those the user agreed to.
            else if (!confirmed.SequenceEqual(RulesInUse())) problem = "The rules didn’t run, because they have changed. Look at them and run them again.";
            else result = await HttpClient.ApplyAsync(new ApplyTransactionRules(true));
        }
        catch (Exception ex) when (IsLostAnswer(ex))
        {
            Logger.LogWarning(ex, "Failed to run the transaction rules");
            problem = "No answer from the server. The rules may have run on some transactions.";
        }

        if (IsLeft) return;
        _isRunning = false;
        if (result is not null)
        {
            Messages.Settle(_run);
            _runResult = $"{Count(result.Examined)} checked, {result.Updated.ToString("N0", CultureInfo.InvariantCulture)} changed.";
            TellRunResult();
            if (_openKey == _run) await CloseAsync();
        }
        else if (problem is not null) Messages.ShowError(problem, () => InvokeAsync(RunAsync), _run);

        List<Guid> RulesInUse() => [.. Rules.Where(rule => rule.IsEnabled).Select(rule => rule.Id)];

        static string Count(int count) => count == 1 ? "1 transaction" : $"{count.ToString("N0", CultureInfo.InvariantCulture)} transactions";
    }

    // A rule deleted while they ran keeps its Undo; the result is told after that.
    private void TellRunResult()
    {
        if (_runResult is not string text || Messages.Current is StatusMessage current && current == _lastDelete) return;
        _runResult = null;
        Messages.Show(text);
    }

    // ---- Opening and closing

    private static string ToKey(Guid id) => id.ToString();

    protected override void OnParametersSet()
    {
        _isClosing = false;
        ShowAddress();
    }

    private void ShowAddress()
    {
        if (Rule == _openKey || Rule is not null && _rules is null) return;

        var rule = Guid.TryParse(Rule, out var id) ? Rules.Find(x => x.Id == id) : null;
        if (Rule is not null && Rule != _new && rule is null && !(Rule is _try or _run && Rules.Count > 0))
        {
            // A link to a rule that is gone, or to nothing that can be open, leads to the list.
            Navigation.NavigateTo(_route, replace: true);
            return;
        }

        var previous = _openId is Guid previousId ? $"rule-{previousId}" : _openKey;
        _openKey = Rule;
        _openId = rule?.Id;
        if (Rule is not null) StartCard(rule);
        else
        {
            AfterRender("placed", false, _focusAfterClosing ?? previous, _focusAfterClosing is not null);
            _focusAfterClosing = null;
        }
    }

    private void StartCard(TransactionRuleDto? rule)
    {
        _shown = rule;
        _shownKey = _openKey;
        _card = null;
        _session++;
        AfterRender("placed", true, _openKey == _new ? "name" : "title");
        if (_labels is null && (rule is not null || _openKey == _new)) _ = LoadLabelsAsync();
    }

    private async Task OpenAsync(string key)
    {
        // The open rule again closes it.
        if (key == _openKey)
        {
            await CloseAsync();
            return;
        }

        // One step in the history for the card, however many rules are looked at.
        Navigation.NavigateTo($"{_route}?rule={key}", new NavigationOptions
        {
            ReplaceHistoryEntry = _openKey is not null,
            HistoryEntryState = _openKey is null ? _openedFromList : Navigation.HistoryEntryState,
        });
    }

    private async Task CloseAsync()
    {
        // Going back takes a moment, and a second step back would leave the page.
        if (_openKey is null || _isClosing || IsLeft || _card is { IsBusy: true }) return;
        _isClosing = true;
        if (Navigation.HistoryEntryState == _openedFromList) await JS.InvokeVoidAsync("history.back");
        else Navigation.NavigateTo(_route, replace: true);
    }

    // Every way out of the card passes here: its own buttons, the list, the menu and Back.
    private async Task OnLeavingAsync(LocationChangingContext context)
    {
        if (_openKey is null || _card is null) return;
        if (!_card.IsBusy && await _card.MayDiscardAsync())
        {
            // Another step back while the question was open replaced this one, so the card stays, with what is typed.
            if (context.CancellationToken.IsCancellationRequested) _card.KeepInput();
            return;
        }

        context.PreventNavigation();
        _isClosing = false;
    }

    [JSInvokable]
    public Task OnEscapeAsync() => CloseAsync();

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        Messages.Changed -= OnMessagesChanged;
        await DetachAsync();
        _self?.Dispose();
    }

    private async Task DetachAsync()
    {
        try
        {
            if (_script is not null)
            {
                await _script.InvokeVoidAsync("detach");
                await _script.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone, and its listeners with it.
        }
    }
}
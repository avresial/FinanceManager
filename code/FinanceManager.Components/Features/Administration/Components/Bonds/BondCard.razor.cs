using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Models;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using MudBlazor;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;

namespace FinanceManager.Components.Features.Administration.Components.Bonds;

/// <summary>
/// One bond: read, changed or added. It keeps what is typed until the API confirms it. Every change
/// names the version of the bond it is based on, so it cannot overwrite somebody else's. When an answer is lost the card reads
/// the bond again and shows it, without claiming whose change it shows.
/// </summary>
public partial class BondCard : ComponentBase, IDisposable
{
    private const string _notSaved = "Not saved.";
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(30);

    private BondDetails? _bond;
    // Read in the background, but not taken over: somebody else changed what is being typed here.
    private BondDetails? _conflicting;
    private IReadOnlyList<Currency> _currencies = [];
    private BondCardView _view;
    private BondDraft _draft = new();
    private string _untouched = string.Empty;
    // The rate being changed; null for a new one.
    private int? _rateId;
    private int _lastKey;
    private readonly Dictionary<string, string> _errors = [];
    private bool _hasCurrencyError;
    // The change that nobody knows the end of while the card is uncertain.
    private BondChange? _unconfirmed;
    private StatusMessage? _feedback;
    private bool _isDisposed;
    private bool _isGone;
    private bool _isDiscarded;
    private bool _isAsking;
    // Unusual rates the user has confirmed for this input, so trying again does not ask again.
    private readonly HashSet<decimal> _confirmedPercents = [];

    /// <summary>The bond to open; null to add one. Read once: the card then keeps the version the API answered with.</summary>
    [Parameter] public BondDetails? Bond { get; set; }
    /// <summary>The bonds in the list: their issuers are suggested, and one named like the bond being added is only new when it is not among them.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<BondDetails> KnownBonds { get; set; } = [];
    [Parameter, EditorRequired] public DateOnly Today { get; set; }
    /// <summary>The bond as it is stored now.</summary>
    [Parameter] public EventCallback<BondDetails> OnSaved { get; set; }
    [Parameter] public EventCallback<BondDetails> OnCreated { get; set; }
    /// <summary>All bonds as they are stored now, read because an answer was lost.</summary>
    [Parameter] public EventCallback<List<BondDetails>> OnListRead { get; set; }
    /// <summary>The bond was deleted here.</summary>
    [Parameter] public EventCallback<BondDetails> OnDeleted { get; set; }
    /// <summary>The bond turned out to be deleted elsewhere.</summary>
    [Parameter] public EventCallback<BondDetails> OnMissing { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }
    /// <summary>Shared by all cards of the page: a deleted rate can reach the server after its card has closed.</summary>
    [Parameter, EditorRequired] public BondVersions Versions { get; set; } = new();
    /// <summary>Calls the script of the page once the change is on the page.</summary>
    [Parameter, EditorRequired] public Action<string, object?[]> Script { get; set; } = (_, _) => { };

    [Inject] public required BondDetailsHttpClient Bonds { get; set; }
    [Inject] public required CurrencyHttpClient Currencies { get; set; }
    [Inject] public required IDialogService Dialogs { get; set; }
    [Inject] public required ILogger<BondCard> Logger { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }

    /// <summary>A change is on its way, so nothing else may happen until it is known how it ended.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>It is not known whether the last change was made.</summary>
    public bool IsUncertain { get; private set; }

    /// <summary>Something is typed that is not saved.</summary>
    public bool IsDirty => !_isDiscarded && _view != BondCardView.Read && _draft.ToText() != _untouched;

    private bool IsLocked => IsBusy || IsUncertain || _isGone;

    private IEnumerable<string> Issuers => KnownBonds.Select(bond => bond.Issuer).Distinct().Order(StringComparer.OrdinalIgnoreCase);

    protected override async Task OnInitializedAsync()
    {
        Messages.Changed += OnMessagesChanged;
        if (Bond is not null)
        {
            Keep(Bond);
            Script("focus", ["title"]);
            return;
        }

        _view = BondCardView.Add;
        _draft = new()
        {
            Currency = DefaultCurrency.PLN.ShortName,
            Start = AdminBondRates.ToInput(Today),
            End = AdminBondRates.ToInput(Today.AddDays(30)),
            Rates = [NewRate(Today.AddYears(1).AddDays(-1))],
        };
        _untouched = _draft.ToText();
        Script("focus", ["name"]);
        await LoadCurrenciesAsync();
    }

    private async Task LoadCurrenciesAsync()
    {
        try
        {
            _currencies = await Currencies.GetAll();
        }
        catch (Exception ex) when (IsLostAnswer(ex))
        {
            Logger.LogError(ex, "Failed to load the currencies");
        }

        _hasCurrencyError = _currencies.Count == 0;
    }

    private void Keep(BondDetails bond)
    {
        _bond = bond;
        _conflicting = null;
    }

    // ---- What the card shows

    private static string Describe(BondRatePeriod period) => period switch
    {
        { LastDay: not DateOnly } => string.IsNullOrWhiteSpace(period.Rate.DateValue) ? "No last day" : period.Rate.DateValue,
        { Start: DateOnly start, LastDay: DateOnly lastDay } => $"{DateFormatter.Format(start)} – {DateFormatter.Format(lastDay)}",
        { LastDay: DateOnly lastDay } => $"Through {DateFormatter.Format(lastDay)}",
    };

    private DateOnly? LastDayWithInterest => _bond is not null
        ? Periods.Where(period => period.IsUsed).Max(period => period.LastDay)
        : _draft.Rates.Where(rate => AdminBondRates.ParsePercent(rate.Percent) > 0).Max(rate => AdminBondRates.ParseDay(rate.LastDay));

    // The rate applied before, or will apply, on a day that has already been valued.
    private bool AffectsPastValues
    {
        get
        {
            if (Periods.FirstOrDefault(period => period.Rate.Id == _rateId) is { IsUsed: true, LastDay: DateOnly end } period && (period.Start ?? end) <= Today) return true;
            if (AdminBondRates.ParseDay(_draft.Rates[0].LastDay) is not DateOnly lastDay) return false;
            var previous = Periods.LastOrDefault(period => period.Rate.Id != _rateId && period.LastDay < lastDay)?.LastDay;
            return (previous?.AddDays(1) ?? _bond!.StartEmissionDate) <= Today;
        }
    }

    private string? Error(string spot) => _errors.GetValueOrDefault(spot);

    private void Tell(string text, bool isProblem = false, Func<Task>? action = null)
    {
        if (_isDisposed) return;
        ClearFeedback();
        Func<Task>? onPage = action is null ? null : () => InvokeAsync(async () =>
        {
            if (_isDisposed) return;
            await action();
            if (!_isDisposed) StateHasChanged();
        });
        _feedback = isProblem ? Messages.ShowError(text, onPage) : Messages.Show(text, onPage);
        StateHasChanged();
    }

    private void ClearFeedback()
    {
        if (_feedback is not StatusMessage feedback) return;
        _feedback = null;
        if (feedback.EndsWithPage) Messages.Close(feedback);
    }

    private void OnMessagesChanged()
    {
        if (!_isDisposed) _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        _isDisposed = true;
        Messages.Changed -= OnMessagesChanged;
        ClearFeedback();
    }

    // ---- What is typed

    private BondRateDraft NewRate(DateOnly lastDay, string percent = "") => new(++_lastKey, AdminBondRates.ToInput(lastDay), percent);

    private void Type(string spot, Action change)
    {
        change();
        ClearError(spot);
    }

    private void ClearError(string spot) => _errors.Remove(spot);

    // The first rate usually lasts a year from the start.
    private void ChangeStart(string text) => Type("start", () =>
    {
        _draft.Start = text;
        if (AdminBondRates.ParseDay(text) is DateOnly start && start > DateOnly.MinValue && _draft.Rates is [{ Percent: "" } rate])
            Type(rate.LastDaySpot, () => rate.LastDay = AdminBondRates.ToInput(AdminBondRates.GetNextLastDay(start.AddDays(-1))));
    });

    private void AddDraftRate()
    {
        if (!Validate(isAddingRate: true)) return;
        // The dates were just checked, and written like this they sort as text.
        _draft.Rates = [.. _draft.Rates.OrderBy(rate => rate.LastDay, StringComparer.Ordinal)];
        var rate = NewRate(AdminBondRates.GetNextLastDay(AdminBondRates.ParseDay(_draft.Rates[^1].LastDay)!.Value));
        _draft.Rates.Add(rate);
        Script("focus", [rate.PercentSpot]);
    }

    private void RemoveDraftRate(BondRateDraft rate)
    {
        var place = _draft.Rates.IndexOf(rate);
        _draft.Rates.Remove(rate);
        ClearError(rate.LastDaySpot);
        ClearError(rate.PercentSpot);
        Tell("Rate removed.", action: () =>
        {
            // Only the rate comes back: everything typed since stays.
            _draft.Rates.Insert(Math.Min(place, _draft.Rates.Count), rate);
            ClearFeedback();
            Script("focus", [rate.PercentSpot]);
            return Task.CompletedTask;
        });
        Script("focus", [_draft.Rates[Math.Min(place, _draft.Rates.Count - 1)].PercentSpot]);
    }

    // A last row that was offered but not filled in is not a rate.
    private bool IsIgnored(BondRateDraft rate) =>
        _view == BondCardView.Add && _draft.Rates.Count > 1 && rate == _draft.Rates[^1] && string.IsNullOrWhiteSpace(rate.Percent);

    private bool Validate(bool isAddingRate = false)
    {
        _errors.Clear();
        if (!isAddingRate && _view != BondCardView.Rate) ValidateDetails();
        if (_view != BondCardView.Details)
        {
            var rates = _draft.Rates.Where(rate => isAddingRate || !IsIgnored(rate)).ToList();
            var others = StoredRates.Where(rate => rate.Id != _rateId).Select(rate => rate.GetLastDay()).ToList();
            foreach (var rate in rates) ValidateRate(rate, [.. others, .. rates.Where(other => other != rate).Select(other => AdminBondRates.ParseDay(other.LastDay))]);
        }

        if (_errors.Count == 0) return true;
        Script("focus", [_errors.Keys.First()]);
        return false;
    }

    private void ValidateDetails()
    {
        if (string.IsNullOrWhiteSpace(_draft.Name)) _errors["name"] = "Enter a name.";
        if (string.IsNullOrWhiteSpace(_draft.Issuer)) _errors["issuer"] = "Enter an issuer.";
        if (_view == BondCardView.Add)
        {
            var start = AdminBondRates.ParseDay(_draft.Start);
            var end = AdminBondRates.ParseDay(_draft.End);
            if (start is null) _errors["start"] = "Choose a start.";
            if (end is null || end < start) _errors["end"] = "Check the end date.";
        }

        CheckNumber("value", AdminBondRates.ParseNumber(_draft.UnitValue), "Enter a positive value.");
        if (_view == BondCardView.Add && !_currencies.Any(currency => currency.ShortName == _draft.Currency)) _errors["currency"] = "Choose a currency.";
    }

    private void ValidateRate(BondRateDraft rate, IReadOnlyList<DateOnly?> others)
    {
        var lastDay = AdminBondRates.ParseDay(rate.LastDay);
        if (lastDay is null || lastDay < (_bond?.StartEmissionDate ?? AdminBondRates.ParseDay(_draft.Start))) _errors[rate.LastDaySpot] = "Check the last day.";
        else if (others.Contains(lastDay)) _errors[rate.LastDaySpot] = "Date already used.";
        CheckNumber(rate.PercentSpot, AdminBondRates.ParsePercent(rate.Percent), "Enter a positive rate.");
    }

    private void CheckNumber(string spot, decimal? number, string problem)
    {
        if (number is not > 0) _errors[spot] = problem;
        // More would be rounded away, and the page would tell something else than what is stored.
        else if (AdminBondRates.HasTooManyDecimals(number.Value)) _errors[spot] = $"Use at most {AdminBondRates.DecimalPlaces} decimals.";
    }

    // ---- Moving between reading and changing

    // What was typed is given up or refused, so the bond is shown as it is stored now.
    private void TakeOverConflicting()
    {
        if (_conflicting is not null) Keep(_conflicting);
    }

    private void ShowRead(string spot)
    {
        TakeOverConflicting();
        _view = BondCardView.Read;
        _draft = new();
        _rateId = null;
        _errors.Clear();
        ClearFeedback();
        Script("focus", [spot]);
    }

    private void StartInput(BondCardView view, BondDraft draft, string spot)
    {
        _view = view;
        _draft = draft;
        _untouched = draft.ToText();
        _isDiscarded = false;
        _confirmedPercents.Clear();
        _errors.Clear();
        ClearFeedback();
        Script("focus", [spot]);
    }

    private void EditDetails()
    {
        if (IsLocked || _bond is null) return;
        StartInput(BondCardView.Details, ToDraft(_bond), "name");
    }

    private void EditRate(BondCalculationMethod? rate)
    {
        if (IsLocked || _bond is null) return;
        // The row can come from before the bond was read again.
        if (rate is not null)
        {
            rate = _bond.CalculationMethods.Find(x => x.Id == rate.Id);
            if (rate is null)
            {
                ShowRead("title");
                return;
            }
        }

        _rateId = rate?.Id;
        var next = AdminBondRates.GetNextLastDay(Periods.Max(period => period.LastDay) ?? _bond.StartEmissionDate.AddDays(-1));
        var draft = rate is null ? NewRate(next) : ToDraft(rate);
        StartInput(BondCardView.Rate, new() { Rates = [draft] }, draft.PercentSpot);
    }

    private static BondDraft ToDraft(BondDetails bond) => new() { Name = bond.Name, Issuer = bond.Issuer, UnitValue = AdminBondRates.ToInput(bond.UnitValue) };

    private BondRateDraft ToDraft(BondCalculationMethod rate) =>
        new(++_lastKey, rate.GetLastDay() is DateOnly lastDay ? AdminBondRates.ToInput(lastDay) : string.Empty, AdminBondRates.ToInput(rate.Rate * 100));

    // The bond was changed elsewhere. What was typed stays, and every other field shows the new value: saving the old one would
    // take that change back.
    private void KeepOnlyWhatIsTyped(BondDetails before, BondDetails now)
    {
        if (_view == BondCardView.Details)
        {
            BondDraft old = ToDraft(before), current = ToDraft(now);
            _untouched = current.ToText();
            if (_draft.Name == old.Name) _draft.Name = current.Name;
            if (_draft.Issuer == old.Issuer) _draft.Issuer = current.Issuer;
            if (_draft.UnitValue == old.UnitValue) _draft.UnitValue = current.UnitValue;
        }
        else if (_view == BondCardView.Rate && before.CalculationMethods.Find(rate => rate.Id == _rateId) is BondCalculationMethod oldRate
            && now.CalculationMethods.Find(rate => rate.Id == _rateId) is BondCalculationMethod newRate)
        {
            BondRateDraft old = ToDraft(oldRate), current = ToDraft(newRate), typed = _draft.Rates[0];
            _untouched = new BondDraft { Rates = [current] }.ToText();
            if (typed.LastDay == old.LastDay) typed.LastDay = current.LastDay;
            if (typed.Percent == old.Percent) typed.Percent = current.Percent;
        }
    }

    private bool IsTypedOver(BondDetails before, BondDetails now)
    {
        if (_view == BondCardView.Details)
        {
            BondDraft old = ToDraft(before), current = ToDraft(now);
            return IsBoth(_draft.Name, old.Name, current.Name) || IsBoth(_draft.Issuer, old.Issuer, current.Issuer)
                || IsBoth(_draft.UnitValue, old.UnitValue, current.UnitValue);
        }

        if (_view != BondCardView.Rate || before.CalculationMethods.Find(rate => rate.Id == _rateId) is not BondCalculationMethod oldRate) return false;
        if (now.CalculationMethods.Find(rate => rate.Id == _rateId) is not BondCalculationMethod newRate) return true;
        BondRateDraft oldInput = ToDraft(oldRate), newInput = ToDraft(newRate), typed = _draft.Rates[0];
        return IsBoth(typed.LastDay, oldInput.LastDay, newInput.LastDay) || IsBoth(typed.Percent, oldInput.Percent, newInput.Percent);

        static bool IsBoth(string typed, string before, string now) => now != before && typed != before && typed != now;
    }

    /// <summary>Asks before typed text is thrown away. True when there is none, or it may go.</summary>
    public async Task<bool> MayDiscardAsync()
    {
        if (!IsDirty) return true;
        // The question is on its way or open: one is enough.
        if (_isAsking) return false;
        _isAsking = true;
        try
        {
            var dialog = await Dialogs.ShowAsync<DiscardChangesDialog>(string.Empty, new DialogOptions { CloseOnEscapeKey = true, MaxWidth = MaxWidth.ExtraSmall });
            if (await dialog.Result is { Canceled: false })
            {
                _isDiscarded = true;
                return true;
            }
        }
        finally
        {
            _isAsking = false;
        }

        Script("restore", []);
        return false;
    }

    /// <summary>What was to be discarded stays after all, so it is asked about again.</summary>
    public void KeepInput() => _isDiscarded = false;

    private async Task LeaveInputAsync(Action next)
    {
        if (IsLocked || !await MayDiscardAsync()) return;
        TakeOverConflicting();
        next();
    }

    private Task CancelAsync()
    {
        if (_view == BondCardView.Add) return OnClose.InvokeAsync();
        var spot = _view == BondCardView.Details ? "details" : _rateId is int id ? $"rate-{id}" : "add-rate";
        return LeaveInputAsync(() => ShowRead(spot));
    }

    /// <summary>One step back: from changing to reading, and from there out of the card.</summary>
    public Task StepBackAsync()
    {
        if (IsBusy) return Task.CompletedTask;
        return _view == BondCardView.Read || IsLocked ? OnClose.InvokeAsync() : CancelAsync();
    }

    private Task OnKeyDownAsync(KeyboardEventArgs args) =>
        args is { Key: "Enter", Repeat: false } && (args.CtrlKey || args.MetaKey) && _view != BondCardView.Read ? SaveAsync() : Task.CompletedTask;

    // ---- Saving

    // Enter in the fields of a new bond must not create it half filled in.
    private Task SaveDetailsAsync() => _view == BondCardView.Details ? SaveAsync() : Task.CompletedTask;

    private async Task SaveAsync(bool opensNext = false)
    {
        // A second Enter must not ask again while the question is on its way or open.
        if (IsLocked || _isAsking || !Validate() || !await MaySaveRatesAsync()) return;
        await (_view switch
        {
            BondCardView.Add => CreateAsync(),
            BondCardView.Details => ChangeDetailsAsync(new(_bond!.Id, _draft.Name.Trim(), _draft.Issuer.Trim(), AdminBondRates.ParseNumber(_draft.UnitValue)!.Value),
                () => SaveAsync()),
            _ when _rateId is int id => ChangeRateAsync(id, ToRate(_draft.Rates[0]), () => SaveAsync()),
            _ => AddRateAsync(ToRate(_draft.Rates[0]), () => SaveAsync(opensNext), opensNext),
        });
    }

    // A rate values the bond for everyone who holds it, so one that was probably typed wrong is asked about first.
    private async Task<bool> MaySaveRatesAsync()
    {
        if (_view == BondCardView.Details) return true;
        var unusual = _draft.Rates.Where(rate => !IsIgnored(rate))
            .Select(rate => (rate.PercentSpot, Percent: AdminBondRates.ParsePercent(rate.Percent)!.Value))
            .Where(rate => !_confirmedPercents.Contains(rate.Percent) && AdminBondRates.GetWarning(rate.Percent) is not null)
            .ToList();
        if (unusual.Count == 0) return true;

        _isAsking = true;
        try
        {
            DialogParameters<UnusualRatesDialog> parameters = new() { { x => x.Warnings, [.. unusual.Select(rate => AdminBondRates.GetWarning(rate.Percent)!).Distinct()] } };
            var dialog = await Dialogs.ShowAsync<UnusualRatesDialog>(string.Empty, parameters, new DialogOptions { CloseOnEscapeKey = true, MaxWidth = MaxWidth.ExtraSmall });
            if (await dialog.Result is { Canceled: false })
            {
                _confirmedPercents.UnionWith(unusual.Select(rate => rate.Percent));
                return true;
            }
        }
        finally
        {
            _isAsking = false;
        }

        if (!_isDisposed) Script("focus", [unusual[0].PercentSpot]);
        return false;
    }

    private static BondCalculationMethod ToRate(BondRateDraft draft) =>
        new() { DateValue = draft.LastDay, Rate = AdminBondRates.ParsePercent(draft.Percent)!.Value / 100 };

    private static bool IsSame(BondCalculationMethod stored, BondCalculationMethod rate) => stored.GetLastDay() == rate.GetLastDay() && stored.Rate == rate.Rate;

    private Task CreateAsync()
    {
        BondDetails bond = new(_draft.Name.Trim(), _draft.Issuer.Trim(), AdminBondRates.ParseDay(_draft.Start)!.Value, AdminBondRates.ParseDay(_draft.End)!.Value,
            [.. _draft.Rates.Where(rate => !IsIgnored(rate)).Select(ToRate).OrderBy(rate => rate.GetLastDay())],
            _currencies.First(currency => currency.ShortName == _draft.Currency), BondType.InflationBond, AdminBondRates.ParseNumber(_draft.UnitValue)!.Value);
        var known = KnownBonds.Select(x => x.Id).ToHashSet();

        return MakeAsync(new(
            token => Bonds.Add(bond, token),
            async token =>
            {
                var bonds = await Bonds.GetAll(token);
                await OnListRead.InvokeAsync(bonds);
                return bonds.Find(x => !known.Contains(x.Id) && string.Equals(x.Name, bond.Name, StringComparison.OrdinalIgnoreCase));
            },
            _ => false,
            async stored =>
            {
                Keep(stored!);
                ShowRead("title");
                Tell("Saved.");
                await OnCreated.InvokeAsync(stored);
            },
            () => SaveAsync())
        { IsCreation = true });
    }

    // Undo is based on the bond as the change to be undone has left it, however long ago that was.
    private Task ChangeDetailsAsync(UpdateBondDetails details, Func<Task> retry, string? undoneVersion = null)
    {
        var bond = _bond!;
        UpdateBondDetails previous = new(bond.Id, bond.Name, bond.Issuer, bond.UnitValue);
        return MakeAsync(Change(
            token => Bonds.Update(details, Versions.Current(undoneVersion ?? bond.Version), token),
            stored => (stored.Name, stored.Issuer, stored.UnitValue) == (details.NameToUpdate, details.IssuerToUpdate, details.UnitValueToUpdate),
            stored => Finish("details", "Saved.", undoneVersion is not null, () => Undo(stored.Version)),
            retry));

        Task Undo(string saved) => ChangeDetailsAsync(previous, () => Undo(saved), saved);
    }

    private Task ChangeRateAsync(int id, BondCalculationMethod rate, Func<Task> retry, string? undoneVersion = null)
    {
        var bond = _bond!;
        var previous = bond.CalculationMethods.Find(x => x.Id == id);
        return MakeAsync(Change(
            token => Bonds.UpdateCalculationMethod(bond.Id, Versions.Current(undoneVersion ?? bond.Version), id, rate, token),
            stored => stored.CalculationMethods.Any(x => x.Id == id && IsSame(x, rate)),
            stored => Finish($"rate-{id}", "Saved.", undoneVersion is not null, CanReturn(previous) ? () => Undo(stored.Version) : null),
            retry));

        Task Undo(string saved) => ChangeRateAsync(id, ToReturn(previous!), () => Undo(saved), saved);
    }

    private Task AddRateAsync(BondCalculationMethod rate, Func<Task> retry, bool opensNext = false, string? undoneVersion = null)
    {
        var bond = _bond!;
        var known = bond.CalculationMethods.Select(x => x.Id).ToHashSet();
        return MakeAsync(Change(
            token => Bonds.AddCalculationMethod(bond.Id, Versions.Current(undoneVersion ?? bond.Version), rate, token),
            stored => stored.CalculationMethods.Any(x => !known.Contains(x.Id) && IsSame(x, rate)),
            stored =>
            {
                if (opensNext)
                {
                    EditRate(null);
                    return;
                }

                var added = stored.CalculationMethods.Find(x => !known.Contains(x.Id));
                Finish(added is null ? "title" : $"rate-{added.Id}", "Saved.", undoneVersion is not null, added is null ? null : () => Undo(added.Id, stored.Version));
            },
            retry));

        Task Undo(int id, string saved) => RemoveRateAsync(id, () => Undo(id, saved), saved);
    }

    private Task RemoveRateAsync()
    {
        if (_rateId is not int id || IsLocked || _bond is not BondDetails bond) return Task.CompletedTask;
        var rate = bond.CalculationMethods.Find(x => x.Id == id);
        if (CanReturn(rate)) return RemoveRateAsync(id, RemoveRateAsync);

        // A legacy rate may be impossible to re-create through the API. Hold its delete until Undo ends.
        ShowRead("title");
        var (client, versions, shown) = (Bonds, Versions, bond);
        Messages.Delete(("admin-bond-rate", id), "Rate", async () =>
        {
            using CancellationTokenSource patience = new(_patience);
            var version = versions.Current(shown.Version);
            var result = await client.RemoveCalculationMethod(bond.Id, version, id, patience.Token);
            if (result.Outcome == BondSaveOutcome.Saved)
            {
                if (result.Bond is not null) versions.Note(version, result.Bond.Version);
                return null;
            }

            BondDetails? stored;
            try
            {
                stored = await client.GetById(bond.Id, patience.Token);
            }
            catch (Exception ex) when (result.Reason is not null && IsLostAnswer(ex))
            {
                Logger.LogWarning(ex, "Could not read bond {BondId} again", bond.Id);
                return result.Reason;
            }

            if (stored?.CalculationMethods.Any(x => x.Id == id) != true) return null;
            await ShowStoredAsync(stored);
            if (result.Reason is null) return "The server did not confirm the deletion.";
            // The message says that somebody changed the bond, so trying again is based on how it is now.
            shown = stored;
            return result.Reason;
        }, () => RefreshAfterRateDeleteAsync(bond.Id));
        return Task.CompletedTask;
    }

    // Without the rates whose delete is still held: it is sent before any other change.
    private IEnumerable<BondCalculationMethod> StoredRates => _bond?.CalculationMethods.Where(rate => !IsDeleted(rate)) ?? [];
    private IReadOnlyList<BondRatePeriod> Periods => _bond is null ? [] : AdminBondRates.GetPeriods(_bond, StoredRates);
    private BondRatePeriod? CurrentPeriod => _bond is null || Today < _bond.StartEmissionDate ? null
        : Periods.FirstOrDefault(period => period.IsUsed && period.LastDay >= Today);

    private bool IsDeleted(BondCalculationMethod rate) => Messages.IsDeleted(("admin-bond-rate", rate.Id));

    private Task RefreshAfterRateDeleteAsync(int id) => InvokeAsync(async () =>
    {
        var stored = await FindAsync(id, CancellationToken.None);
        if (stored is not null) await ShowStoredAsync(stored);
    });

    // The list needs it too, also when this card is closed by now.
    private Task ShowStoredAsync(BondDetails stored) => InvokeAsync(async () =>
    {
        if (!_isDisposed) ShowStored(stored);
        await OnSaved.InvokeAsync(stored);
    });

    /// <summary>
    /// Shows the bond as it was just read, and keeps what is typed. When somebody else changed the same field, the card keeps
    /// its version, so saving is refused and the user is told. A rate deleted here is no such change.
    /// </summary>
    public void ShowStored(BondDetails stored)
    {
        if (_bond?.Id != stored.Id || _bond.Version == stored.Version) return;
        if (stored.Version != Versions.Current(_bond.Version) && IsTypedOver(_bond, stored))
        {
            _conflicting = stored;
            return;
        }

        KeepWithInput(stored);
        // The input stays open for a rate that is gone too: saving adds it again.
        IsRateGone();
        StateHasChanged();
    }

    private Task RemoveRateAsync(int id, Func<Task> retry, string? undoneVersion = null)
    {
        var place = Periods.Index().FirstOrDefault(x => x.Item.Rate.Id == id);
        var bond = _bond!;
        return MakeAsync(Change(
            token => Bonds.RemoveCalculationMethod(bond.Id, Versions.Current(undoneVersion ?? bond.Version), id, token),
            stored => stored.CalculationMethods.All(x => x.Id != id),
            stored => Finish($"rate-{Periods[Math.Min(place.Index, Periods.Count - 1)].Rate.Id}", DescribeRemoval(place.Item), undoneVersion is not null,
                CanReturn(place.Item?.Rate) ? () => Undo(stored.Version) : null),
            retry));

        Task Undo(string saved) => AddRateAsync(ToReturn(place.Item!.Rate), () => Undo(saved), undoneVersion: saved);
    }

    // Old data can hold rates that the API no longer takes: with a date that cannot be read, or with the last day of another.
    private bool CanReturn([NotNullWhen(true)] BondCalculationMethod? rate) =>
        rate is { DateOperator: DateOperator.UntilDate } && rate.GetLastDay() is DateOnly lastDay && StoredRates.All(x => x.Id == rate.Id || x.GetLastDay() != lastDay);

    // Old data can hold dates written in a way that the API no longer takes.
    private static BondCalculationMethod ToReturn(BondCalculationMethod rate) => rate with { DateValue = AdminBondRates.ToInput(rate.GetLastDay()!.Value) };

    // What applies on the days of the removed rate now, read from the bond as it is stored.
    private string DescribeRemoval(BondRatePeriod? removed)
    {
        if (removed is not { IsUsed: true, LastDay: DateOnly lastDay }) return "Rate removed.";
        var first = removed.Start ?? lastDay;
        return AdminBondRates.GetPeriod(_bond!, first) is BondRatePeriod now
            ? $"{AdminBondRates.FormatRate(now.Rate.Rate)} now applies from {DateFormatter.Format(first)} through {DateFormatter.Format(now.LastDay!.Value)}."
            : $"No interest from {DateFormatter.Format(first)}.";
    }

    private void Finish(string spot, string text, bool isUndo, Func<Task>? undo)
    {
        ShowRead(spot);
        Tell(isUndo ? "Change undone." : text, action: isUndo ? null : undo);
    }

    private Task DeleteAsync() => IsLocked || _bond is not BondDetails bond
        ? Task.CompletedTask
        : OnDeleted.InvokeAsync(bond);

    private BondChange Change(Func<CancellationToken, Task<BondSaveResult>> send, Func<BondDetails, bool> isMade, Action<BondDetails> onMade, Func<Task> retry)
    {
        var id = _bond!.Id;
        return new(send, token => FindAsync(id, token), isMade, async stored =>
        {
            Keep(stored!);
            onMade(stored!);
            await OnSaved.InvokeAsync(stored);
        }, retry);
    }

    private async Task<BondDetails?> FindAsync(int id, CancellationToken cancellationToken)
    {
        try
        {
            return await Bonds.GetById(id, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task MakeAsync(BondChange change)
    {
        if (IsLocked || _isDisposed) return;
        IsBusy = true;
        ClearFeedback();
        StateHasChanged();
        if (!await Messages.SendDeletesAsync() || _isDisposed)
        {
            IsBusy = false;
            return;
        }

        using CancellationTokenSource patience = new(_patience);
        var result = await change.Send(patience.Token);
        if (_isDisposed) return;
        // A confirmed change to a bond always comes with the bond.
        if (result is { Outcome: BondSaveOutcome.Refused })
        {
            await TellRefusedAsync(change, result.Reason);
            return;
        }

        if (result is { Outcome: BondSaveOutcome.Saved } && result.Bond is not null)
        {
            IsBusy = false;
            await change.OnMade(result.Bond);
        }
        else await CheckAsync(change);
    }

    // Reads the bond again, because the answer does not tell whether the change was made.
    private async Task CheckAsync(BondChange change)
    {
        IsBusy = true;
        StateHasChanged();

        BondDetails? stored;
        using CancellationTokenSource patience = new(_patience);
        try
        {
            stored = await change.Read(patience.Token);
        }
        catch (Exception ex) when (IsLostAnswer(ex))
        {
            Logger.LogError(ex, "Could not find out whether a change to a bond was made");
            IsBusy = false;
            IsUncertain = true;
            _unconfirmed = change;
            Tell("The server did not confirm this change, so it may or may not have been made.", true, () => CheckAsync(change));
            return;
        }

        if (_isDisposed) return;
        if (change.IsCreation)
        {
            TellCreationUnconfirmed(change, stored);
            return;
        }

        IsUncertain = false;
        await TellReadAgainAsync(change, stored);
    }

    // The change can still arrive, and what the bond shows can be somebody else's change. So this only tells what is stored now.
    // Trying again is offered only while the bond is as it was: the new request would be based on what was read now, and so take
    // back a change that nobody has told the user about.
    private async Task TellReadAgainAsync(BondChange change, BondDetails? stored)
    {
        IsBusy = false;
        if (stored is null)
        {
            await TellGoneAsync();
            return;
        }

        var isChanged = stored.Version != _bond!.Version;
        KeepWithInput(stored);
        if (change.IsMade(stored))
        {
            ShowRead("title");
            Tell("No answer came. This is the bond as it is stored now.");
        }
        else if (IsRateGone()) Tell("No answer came. This rate is no longer stored. Save to add it again.", true);
        else if (isChanged)
        {
            Tell("No answer came. This bond was changed in the meantime. Check it and try again.", true);
            Script("restore", []);
        }
        else
        {
            Tell("No answer came. Your change is not stored now, but may still arrive.",
                true, change.Retry);
            Script("restore", []);
        }

        await OnSaved.InvokeAsync(stored);
    }

    // Trying again at once could add the bond twice, so the input stays locked until the user has decided. What the list has is
    // told here too: on a phone the card covers it.
    private void TellCreationUnconfirmed(BondChange change, BondDetails? similar)
    {
        IsBusy = false;
        IsUncertain = true;
        _unconfirmed = change;
        Tell(similar is not null
            ? $"Not confirmed. The list now has “{similar.Name}” from {similar.Issuer}, {MoneyFormatter.FormatPrecise(similar.UnitValue, similar.Currency.ShortName)}. Check whether it is yours before you add it again."
            : "Not confirmed. The list has no new bond with this name, but it may still appear. Check the list before you add it again.",
            true, action: () => CheckAsync(change));
    }

    // On the card too, because the message can be closed while everything here is still locked.
    private Task CheckAgainAsync() => _unconfirmed is BondChange change && !IsBusy ? CheckAsync(change) : Task.CompletedTask;

    private void EditAgain()
    {
        IsUncertain = false;
        ClearFeedback();
        Script("focus", ["name"]);
    }

    private async Task TellRefusedAsync(BondChange change, string? reason)
    {
        var stored = _conflicting ?? _bond;
        // A reason means that the bond is not as it was shown.
        if (reason is not null && _bond is not null)
        {
            try
            {
                using CancellationTokenSource patience = new(_patience);
                stored = await FindAsync(_bond.Id, patience.Token);
            }
            catch (Exception ex) when (IsLostAnswer(ex))
            {
                Logger.LogWarning(ex, "Could not read bond {BondId} again", _bond.Id);
            }
        }

        await TellNotMadeAsync(change, stored, reason);
    }

    // Everything typed stays.
    private async Task TellNotMadeAsync(BondChange change, BondDetails? stored, string? reason)
    {
        if (_isDisposed) return;
        IsBusy = false;
        if (stored is null && !change.IsCreation)
        {
            await TellGoneAsync();
            return;
        }

        // The bond has it already: an earlier request whose answer was lost can have arrived after all.
        if (stored is not null && stored.Version != _bond?.Version && change.IsMade(stored))
        {
            Keep(stored);
            ShowRead("title");
            Tell("This bond was changed in the meantime. This is how it is stored now.");
            await OnSaved.InvokeAsync(stored);
            return;
        }

        // Trying again at once would take back a change that the user has not been told about.
        if (stored is not null && stored.Version != _bond?.Version) reason ??= "This bond was changed in the meantime. Check it and try again.";
        if (stored is not null) KeepWithInput(stored);
        if (IsRateGone()) Tell("Not saved. This rate was removed in the meantime. Save to add it again.", true);
        else if (reason is not null) Tell($"Not saved. {reason}", true);
        else Tell(_notSaved, true, change.Retry);

        Script("restore", []);
        if (stored is not null) await OnSaved.InvokeAsync(stored);
    }

    private Task TellGoneAsync()
    {
        _isGone = true;
        Tell("This bond no longer exists.", true);
        return OnMissing.InvokeAsync(_bond);
    }

    private void KeepWithInput(BondDetails stored)
    {
        KeepOnlyWhatIsTyped(_bond!, stored);
        Keep(stored);
    }

    // The rate being changed is not there any more. What is typed can become a new one.
    private bool IsRateGone()
    {
        if (_view != BondCardView.Rate || _rateId is not int id || _bond!.CalculationMethods.Any(rate => rate.Id == id)) return false;
        _rateId = null;
        return true;
    }

    private static bool IsLostAnswer(Exception ex) => ex is HttpRequestException or OperationCanceledException or JsonException;
}
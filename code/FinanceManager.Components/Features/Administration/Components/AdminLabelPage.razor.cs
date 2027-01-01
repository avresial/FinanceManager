using FinanceManager.Components.Features.Administration.Components.Labels;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

/// <summary>
/// The list of labels, changed in place: a click on a name turns it into a field, and the spending type is a list in the row.
/// </summary>
public partial class AdminLabelPage : ComponentBase, IDisposable
{
    private enum Control { Search, AddLabel, NewLabel, Name, Draft, Spending, Remove }

    private const int _pageSize = 20;
    // What the database stores.
    private const int _maxNameLength = 200;
    private const string _cancelKey = "Escape";
    private static readonly (Control, int) _search = (Control.Search, 0);
    private static readonly (Control, int) _addLabel = (Control.AddLabel, 0);
    private static readonly (Control, int) _newLabel = (Control.NewLabel, 0);
    private static readonly string[] _spendingTypes =
        [FinancialLabelClassificationCatalog.EssentialValue, FinancialLabelClassificationCatalog.WantValue, FinancialLabelClassificationCatalog.InvestmentValue];

    private readonly List<LabelEntry> _labels = [];
    // Found when the search was typed, so a renamed label does not leave the list under the user's hands.
    private List<LabelEntry> _found = [];
    // An answer that was on its way when they were removed must not bring them back.
    private readonly HashSet<int> _removedIds = [];
    private bool _isLoading = true;
    private bool _hasLoadError;
    private string _searchText = string.Empty;
    private int _page;

    private string? _newName;
    private string? _newNameProblem;
    private bool _isAdding;
    private LabelEntry? _added;

    private readonly Dictionary<(Control, int), ElementReference> _controls = [];
    private (Control, int)? _focusAfterRender;
    private int _focusMoves;
    private LabelEntry? _entered;
    private LabelEntry? _focused;

    // The last message with an Undo. A newer change of the same label ends it.
    private (LabelEntry Label, StatusMessage Message)? _undo;
    private bool _isDisposed;
    private bool _isSignedOut;
    private int _pendingSaves;

    [Inject] public required FinancialLabelHttpClient LabelClient { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required IDialogService Dialogs { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }

    // Without a session no answer counts any more, even while the page is still there for a moment.
    private bool IsLeft => _isDisposed || _isSignedOut;

    private int PageCount => (_found.Count + _pageSize - 1) / _pageSize;

    private List<LabelEntry> Shown => [.. _found.Skip(_page * _pageSize).Take(_pageSize)];

    protected override Task OnInitializedAsync()
    {
        LoginService.LogginStateChanged += OnLoginStateChanged;
        return LoadFirstAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (IsLeft || _focusAfterRender is not (Control, int) target) return;
        _focusAfterRender = null;
        if (OnScreen(target) is (Control, int) shown && _controls.TryGetValue(shown, out var control)) await control.FocusAsync();
    }

    /// <summary>
    /// The control that now stands where the wanted one was, or null when its row is not shown. The browser throws on a control that is gone.
    /// </summary>
    private (Control, int)? OnScreen((Control Control, int Id) target)
    {
        if (target.Id == 0)
        {
            if (_newName is not null) return _newLabel;
            return target == _newLabel ? _addLabel : target;
        }

        if (Shown.Find(label => label.Id == target.Id) is not LabelEntry label) return null;
        if (label.Draft is not null) return (Control.Draft, label.Id);
        if (target.Control == Control.Spending || label.IsSavingName || label.IsRemoving) return (Control.Spending, label.Id);
        return (target.Control == Control.Remove || IsProtected(label) ? Control.Remove : Control.Name, label.Id);
    }

    // Runs after the row, if there is one, has noted that the focus entered it.
    private void NoteFocus()
    {
        _focusMoves++;
        (_focused, _entered) = (_entered, null);
    }

    private async Task LoadFirstAsync()
    {
        _isLoading = true;
        _hasLoadError = false;
        var isLoaded = await LoadAsync();
        _isLoading = false;
        // A label added meanwhile has brought the list with it.
        _hasLoadError = !isLoaded && _labels.Count == 0;
        if (isLoaded && _labels.Count == 0 && _newName is null) OpenNewLabel();
    }

    /// <summary>Adds what the list does not have yet. What it has stays as it is, because a change on it may be newer than the answer.</summary>
    private async Task<bool> LoadAsync()
    {
        List<FinancialLabel> stored;
        try
        {
            var count = await LabelClient.GetCount();
            stored = count == 0 ? [] : await LabelClient.Get(0, count);
        }
        catch (Exception)
        {
            return false;
        }

        _labels.AddRange(stored
            .Where(item => !_removedIds.Contains(item.Id) && _labels.TrueForAll(label => label.Id != item.Id))
            .Select(item => new LabelEntry(item)));
        _labels.Sort((one, other) => (string.Compare(one.SortName, other.SortName, StringComparison.CurrentCultureIgnoreCase), one.Id.CompareTo(other.Id)) switch
        {
            (0, var byId) => byId,
            (var byName, _) => byName,
        });
        Find();
        _hasLoadError = false;
        return true;
    }

    private void Search(string? text)
    {
        _searchText = text ?? string.Empty;
        _page = 0;
        Find();
    }

    private void Find()
    {
        _found = [.. _labels.Where(label => label.Name.Contains(_searchText.Trim(), StringComparison.OrdinalIgnoreCase))];
        StayOnAPage();
    }

    // The last page may have become empty.
    private void StayOnAPage() => _page = Math.Clamp(_page, 0, Math.Max(0, PageCount - 1));

    private void ClearSearch()
    {
        Search(null);
        _focusAfterRender = _search;
    }

    // The server refuses it for the same reason. Of duplicates in an older database all but one may go.
    private bool IsProtected(LabelEntry label) =>
        WellKnownFinancialLabels.IsSalary(label.Name) && _labels.Count(other => WellKnownFinancialLabels.IsSalary(other.Name)) == 1;

    private static string ProtectedReason(LabelEntry label) =>
        $"{label.Name} must stay: What you keep, Investment rate and Investment paycheck look for this name.";

    private void Edit(LabelEntry label)
    {
        // Another name that was opened but not changed closes; typed text stays.
        foreach (var other in _labels.Where(other => other.Draft == other.Name && !other.IsSavingName)) EndEdit(other);
        label.Draft = label.Name;
        _focusAfterRender = (Control.Draft, label.Id);
    }

    private void CancelEdit(LabelEntry label)
    {
        if (label.Draft is null || label.IsSavingName) return;
        EndEdit(label);
        Messages.Settle(NameKey(label));
        _focusAfterRender = (Control.Name, label.Id);
    }

    private static void EndEdit(LabelEntry label) => (label.Draft, label.DraftProblem) = (null, null);

    private async Task SaveNameAsync(LabelEntry label)
    {
        if (label.Draft?.Trim() is not string name || label.IsSavingName || label.IsRemoving) return;
        if (name.Length == 0)
        {
            label.DraftProblem = "Enter a name.";
            _focusAfterRender = (Control.Draft, label.Id);
            return;
        }

        if (name == label.Name)
        {
            CancelEdit(label);
            return;
        }

        var focusMoves = _focusMoves;
        var result = await RenameAsync(label, name);
        if (IsLeft) return;
        if (result.IsSaved) EndEdit(label);
        else if (result.Refusal is not null) label.DraftProblem = result.Refusal;
        else Messages.ShowError($"{label.Name} was not renamed. {result.Problem}", () => OnPageAsync(() => SaveNameAsync(label)), NameKey(label));
        // The user may have gone on to something else meanwhile.
        if (focusMoves == _focusMoves) _focusAfterRender = (result.IsSaved ? Control.Name : Control.Draft, label.Id);
    }

    /// <param name="expected">For an Undo: the name it replaces. Another name stored by now stays.</param>
    private async Task<LabelSaveResult> RenameAsync(LabelEntry label, string name, string? expected = null)
    {
        var oldName = label.Name;
        EndUndo(label);
        Messages.Settle(NameKey(label));
        label.IsSavingName = true;
        var result = await SendAsync(() => LabelClient.UpdateName(label.Id, name, expected));
        var read = result.IsChangedMeanwhile && !IsLeft ? await ReadStoredAsync(label.Id) : default;
        label.IsSavingName = false;
        if (IsLeft)
        {
            if (!result.IsSaved) TellAfterLeaving($"{oldName} was not renamed. {result.Problem}");
            return result;
        }

        if (result.IsChangedMeanwhile)
        {
            if (read.Stored is not null) label.Name = read.Stored.Name;
            // An open field that was not typed in must not put the old name back.
            if (label.Draft == oldName) EndEdit(label);
            TellChangedMeanwhile(label, oldName, read, $"It is now {label.Name}.", NameKey(label));
            return result;
        }

        if (!result.IsSaved) return result;
        label.Name = name;
        // The server would refuse to rename the only Salary label back.
        OfferUndo(label, $"{oldName} is now {name}.", IsProtected(label) ? null : async () =>
        {
            var undone = await RenameAsync(label, oldName, name);
            if (!undone.IsSaved && !undone.IsChangedMeanwhile && !IsLeft) Messages.ShowError($"{name} was not renamed back. {undone.Problem}", about: NameKey(label));
        });
        return result;
    }

    /// <summary>
    /// Shows the new type at once and saves it. A second change of the same label waits for the first, so the last one wins.
    /// </summary>
    /// <param name="expected">For an Undo: the type it replaces. Another type stored by now stays.</param>
    private async Task ChangeSpendingAsync(LabelEntry label, string? type, string? expected = null)
    {
        if (string.IsNullOrEmpty(type) || label.IsRemoving) return;
        EndUndo(label);
        Messages.Settle(SpendingKey(label));
        label.Spending = type;
        if (label.IsSavingSpending) return;

        label.IsSavingSpending = true;
        var before = label.SavedSpending;
        LabelSaveResult result;
        (bool IsRead, FinancialLabel? Stored) read;
        // One save until the last type is sent, so a sign-out between two of them is still noticed.
        _pendingSaves++;
        do
        {
            type = label.Spending;
            result = await SendAsync(() => LabelClient.AddClassification(
                new(label.Id, FinancialLabelClassificationCatalog.SpendingNecessityKind, type, expected)));
            // A type picked after the Undo is an ordinary change.
            expected = null;
            if (result.IsSaved) label.SavedSpending = type;
            read = result.IsChangedMeanwhile && !IsLeft ? await ReadStoredAsync(label.Id) : default;
            // What is stored now is what a later failure goes back to, and what a later Undo offers.
            if (read.Stored is not null) before = label.SavedSpending = LabelEntry.SpendingOf(read.Stored);
            if (read is (true, null)) break;
        }
        while (label.Spending != type && !_isSignedOut);
        _pendingSaves--;
        StopListening();
        label.IsSavingSpending = false;

        if (!result.IsSaved)
        {
            var problem = $"{label.Name} was not changed to {type}. {result.Problem}";
            if (IsLeft)
            {
                TellAfterLeaving(problem);
                return;
            }

            if (result.IsChangedMeanwhile)
            {
                label.Spending = label.SavedSpending;
                if (_labels.Contains(label))
                    TellChangedMeanwhile(label, label.Name, read, $"Spending is now {label.Spending ?? "not set"}.", SpendingKey(label));
                return;
            }

            label.Spending = label.SavedSpending;
            // Removed meanwhile, so there is nothing left to change.
            if (_labels.Contains(label)) Messages.ShowError(problem, () => OnPageAsync(() => ChangeSpendingAsync(label, type)), SpendingKey(label));
            return;
        }

        if (IsLeft || before == type || !_labels.Contains(label)) return;
        // The server cannot go back to "Not set".
        OfferUndo(label, $"{label.Name} is now {type}.", before is null ? null : () => ChangeSpendingAsync(label, before, type));
    }

    private void OpenNewLabel()
    {
        // Its field makes room for the name, and a list narrowed by an unseen search would look incomplete.
        if (_searchText.Length > 0) Search(null);
        _newName = string.Empty;
        _focusAfterRender = _newLabel;
    }

    private void CloseNewLabel()
    {
        if (_isAdding) return;
        (_newName, _newNameProblem) = (null, null);
        _focusAfterRender = _addLabel;
    }

    private async Task AddNewLabelAsync()
    {
        if (_isAdding || _newName is null) return;
        var name = _newName.Trim();
        if (name.Length == 0)
        {
            _newNameProblem = "Enter a name.";
            _focusAfterRender = _newLabel;
            return;
        }

        _isAdding = true;
        var focusMoves = _focusMoves;
        var knownIds = _labels.Select(label => label.Id).ToHashSet();
        var result = await AddAsync(name);
        _isAdding = false;
        if (IsLeft) return;
        if (!result.IsSaved)
        {
            _newNameProblem = result.Refusal ?? "It was not added. Try again.";
            if (focusMoves == _focusMoves) _focusAfterRender = _newLabel;
            return;
        }

        (_newName, _newNameProblem) = (null, null);
        // A label renamed elsewhere may still be shown under the same name.
        _added = _labels.Find(label => !knownIds.Contains(label.Id) && FinancialLabelNames.Comparer.Equals(label.Name, name));
        // The user may have gone on to a row meanwhile, so neither the page nor the focus moves.
        if (focusMoves != _focusMoves) return;
        _focusAfterRender = _addLabel;
        if (_added is null) return;
        _page = _found.IndexOf(_added) / _pageSize;
        // What the new label still needs.
        _focusAfterRender = (Control.Spending, _added.Id);
    }

    private async Task<LabelSaveResult> AddAsync(string name)
    {
        var result = await SendAsync(() => LabelClient.Add(new(name)));
        if (!result.IsSaved)
        {
            if (IsLeft) TellAfterLeaving($"{name} was not added. {result.Problem}");
            return result;
        }

        if (IsLeft) return result;
        // The answer does not say which id it got.
        var isRefreshed = await LoadAsync();
        if (IsLeft) return result;
        if (isRefreshed) Messages.Show($"{name} added.");
        else TellNotRefreshed(name);
        return result;
    }

    private void TellNotRefreshed(string name) =>
        Messages.ShowError($"{name} was added, but the list could not be refreshed.", () => OnPageAsync(async () =>
        {
            if (!await LoadAsync() && !IsLeft) TellNotRefreshed(name);
        }));

    private Task SuggestAsync() => Dialogs.ShowAsync<LabelSuggestionsDialog>(null, new DialogParameters<LabelSuggestionsDialog>
    {
        { dialog => dialog.Add, AddSuggestedAsync },
    }, new DialogOptions { CloseOnEscapeKey = true, MaxWidth = MaxWidth.ExtraSmall, FullWidth = true });

    private async Task<bool> AddSuggestedAsync(string name)
    {
        var result = await AddAsync(name);
        if (IsLeft) return result.IsSaved;
        if (!result.IsSaved) Messages.ShowError($"{name} was not added. {result.Problem}");
        StateHasChanged();
        return result.IsSaved;
    }

    // Asks first, unlike other deletes: it changes the transactions of every user.
    private async Task AskToRemoveAsync(LabelEntry label, MouseEventArgs click)
    {
        // The second half of a double click on Cancel, which was in the same place.
        if (click.Detail > 1 || label.IsRemoving) return;
        if (await Dialogs.ShowMessageBoxAsync("Remove label?",
            $"\"{label.Name}\" is removed from all users' transactions. The transactions themselves stay. This cannot be undone.",
            yesText: "Remove", cancelText: "Cancel", options: new DialogOptions { CloseOnEscapeKey = true }) == true)
            await RemoveAsync(label);
        else
            _focusAfterRender = (Control.Remove, label.Id);
    }

    private async Task RemoveAsync(LabelEntry label)
    {
        if (IsLeft || label.IsRemoving) return;
        EndUndo(label);
        Messages.Settle(RemoveKey(label));
        label.IsRemoving = true;
        StateHasChanged();
        var focusMoves = _focusMoves;
        var result = await SendAsync(() => LabelClient.Delete(label.Id));
        label.IsRemoving = false;
        if (_isSignedOut) return;
        if (!result.IsSaved)
        {
            // Try again works on this page, so it is not offered once the user has left.
            Messages.ShowError($"{label.Name} was not removed. {result.Problem}", IsLeft ? null : () => OnPageAsync(() => RemoveAsync(label)), RemoveKey(label));
            if (focusMoves == _focusMoves) _focusAfterRender = (Control.Remove, label.Id);
            return;
        }

        // What failed on it before does not matter any more.
        Messages.Settle(NameKey(label));
        Messages.Settle(SpendingKey(label));
        Messages.Show($"{label.Name} removed.");
        if (IsLeft) return;
        var place = Shown.IndexOf(label);
        Drop(label);
        // The question gives the focus back to this row when it closes, which is no move of the user.
        if ((focusMoves != _focusMoves && _focused != label) || place < 0) return;
        var shown = Shown;
        _focusAfterRender = shown.Count == 0 ? _search : (Control.Remove, shown[Math.Min(place, shown.Count - 1)].Id);
    }

    private void Drop(LabelEntry label)
    {
        _removedIds.Add(label.Id);
        _labels.Remove(label);
        _found.Remove(label);
        StayOnAPage();
    }

    /// <summary>What the server has for the label now. No label when it was removed; not read when the server does not answer.</summary>
    private async Task<(bool IsRead, FinancialLabel? Stored)> ReadStoredAsync(int id)
    {
        _pendingSaves++;
        try
        {
            // Everything in one request: the list has no order, so a count taken before could cut the label off.
            return (true, (await LabelClient.Get(0, int.MaxValue)).Find(label => label.Id == id));
        }
        catch (Exception)
        {
            return default;
        }
        finally
        {
            _pendingSaves--;
            StopListening();
        }
    }

    // Nothing to try again: the newer change stays.
    private void TellChangedMeanwhile(
        LabelEntry label, string name, (bool IsRead, FinancialLabel? Stored) read, string current, object about)
    {
        if (read is (true, null))
        {
            Drop(label);
            Messages.Settle(NameKey(label));
            Messages.Settle(SpendingKey(label));
            Messages.ShowError($"{name} was removed by someone else meanwhile.", about: about);
            return;
        }

        Messages.ShowError($"{name} was changed by someone else meanwhile.{(read.IsRead ? $" {current}" : null)}", about: about);
    }

    private async Task<LabelSaveResult> SendAsync(Func<Task<bool>> send)
    {
        _pendingSaves++;
        try
        {
            return new(await send());
        }
        catch (InvalidOperationException ex)
        {
            return new(false, ex.Message, ex is LabelChangedException);
        }
        finally
        {
            _pendingSaves--;
            StopListening();
        }
    }

    private void OfferUndo(LabelEntry label, string text, Func<Task>? undo) =>
        _undo = (label, Messages.Show(text, undo is null ? null : () => OnPageAsync(undo)));

    private void EndUndo(LabelEntry label)
    {
        if (_undo is not var (changed, message) || changed != label) return;
        _undo = null;
        Messages.Close(message);
    }

    // Somebody who signed out must not hear about it, and neither must whoever signs in next.
    private void TellAfterLeaving(string problem)
    {
        if (!_isSignedOut) Messages.ShowError(problem);
    }

    private Task OnPageAsync(Func<Task> action) => InvokeAsync(async () =>
    {
        if (IsLeft) return;
        var run = action();
        StateHasChanged();
        await run;
        if (!IsLeft) StateHasChanged();
    });

    private static object NameKey(LabelEntry label) => ("label-name", label.Id);
    private static object SpendingKey(LabelEntry label) => ("label-spending", label.Id);
    private static object RemoveKey(LabelEntry label) => ("label-remove", label.Id);

    private void OnLoginStateChanged(bool isSignedIn) => _isSignedOut |= !isSignedIn;

    public void Dispose()
    {
        _isDisposed = true;
        StopListening();
    }

    // Goes on after the page is left for as long as an answer is on its way.
    private void StopListening()
    {
        if (_isDisposed && _pendingSaves == 0) LoginService.LogginStateChanged -= OnLoginStateChanged;
    }
}
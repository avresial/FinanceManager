using FinanceManager.Components.Features.Administration.Components.Users;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.GiftCodes;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using System.Globalization;
using System.Net;

namespace FinanceManager.Components.Features.Administration.Components;

/// <summary>
/// The list of users and, beside or above it, the card of one person. The address says who is open (<c>?user=7</c>), so Back
/// closes the card. It is a query and not a part of the path because the router scrolls to the top for every new path, and
/// nothing in the list may move.
/// </summary>
public partial class AdminUsers : ComponentBase, IAsyncDisposable
{
    private const string _route = "Admin/Users";
    // Kept with the history entry of a person who was opened from the list: Back leads to the list.
    private const string _openedFromList = "opened-from-list";
    private const string _notSaved = "Not saved. Nothing has changed.";
    // Without a confirmation the change may have been made after all, so these never say that nothing has changed.
    private const string _notConfirmed = "The server did not confirm this change, so it may or may not have been made. Reload the page to check.";
    private const string _passwordNotConfirmed = "The server did not confirm the new password, so it may or may not be in use. You can safely save it again.";
    private const string _codeNotConfirmed = "The server did not confirm this, so a code may exist. Check the Gift codes page before you create another.";
    private const string _revokeNotConfirmed = "The server did not confirm this, so the code may still work. Check the Gift codes page if this stays so.";
    private const int _maxNoteLength = 200;

    private readonly SideCardPosition _sideCard = new();
    private ElementReference _root;
    private DotNetObjectReference<AdminUsers>? _self;
    private IJSObjectReference? _script;
    private bool _isAttaching;
    private bool _isDisposed;

    private List<UserDetails>? _users;
    private List<UserDetails> _listed = [];
    private bool _hasLoadError;
    private int? _ownUserId;
    private string _search = string.Empty;
    private UserListFilter _filter;
    private int _limit = UserList.PageSize;

    private UserDetails? _open;
    private UserDetails? _shown;
    private bool _isClosing;
    private bool _isPasswordOpen;
    private readonly Dictionary<int, User?> _profiles = [];
    // A code can be read only once, so it stays as long as the page.
    private readonly Dictionary<(int UserId, PricingLevel Plan), GeneratedGiftCode> _codes = [];
    private readonly HashSet<string> _busy = [];

    // What the script does once the page shows the change.
    private readonly Queue<(string Function, object?[] Args)> _afterRender = [];
    private string? _focusAfterClosing;

    [SupplyParameterFromQuery(Name = "user")] public string? User { get; set; }

    [Inject] public required AdministrationUsersHttpClient Users { get; set; }
    [Inject] public required GiftCodeHttpClient GiftCodes { get; set; }
    [Inject] public required IUserService Profiles { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required IDialogService Dialogs { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required IDateTimeProvider Clock { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required ILogger<AdminUsers> Logger { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        _hasLoadError = false;
        try
        {
            _ownUserId = (await LoginService.GetLoggedUser())?.UserId;
            _users = await Users.GetUsers(0, int.MaxValue);
            List();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load the users");
            _hasLoadError = true;
        }
    }

    private async Task LoadAgainAsync()
    {
        await LoadAsync();
        if (!_isDisposed) OnParametersSet();
    }

    protected override void OnParametersSet()
    {
        _isClosing = false;
        if (_users is null) return;

        var user = int.TryParse(User, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? _users.Find(user => user.UserId == id) : null;
        // A link to a user who is gone, or to nothing that can be a user, leads to the list.
        if (user is null && User is not null) Navigation.NavigateTo(_route, replace: true);
        if (user == _open) return;

        var previous = _open;
        _open = user;
        _shown = user ?? _shown;
        _isPasswordOpen = false;
        AfterRender("placed", user?.UserId, previous?.UserId, user is null ? _focusAfterClosing : null);
        _focusAfterClosing = null;
        if (user is null) return;
        if (_profiles.GetValueOrDefault(user.UserId) is null) _ = LoadProfileAsync(user.UserId);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_users is null || _isAttaching && _script is null) return;
        if (!_isAttaching)
        {
            _isAttaching = true;
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Administration/Components/AdminUsers.razor.js");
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
        _afterRender.Enqueue((function, args));
        StateHasChanged();
    }

    // ---- The list

    private void List() => _listed = AdminUserList.Select(_users!, _search, _filter);

    private void Find(string search)
    {
        _search = search;
        _limit = UserList.PageSize;
        List();
    }

    private void Show(UserListFilter filter)
    {
        _filter = filter;
        _limit = UserList.PageSize;
        List();
    }

    private void ClearSearch()
    {
        Find(string.Empty);
        AfterRender("focus", "search");
    }

    private void ShowMore(MouseEventArgs click)
    {
        var firstNew = _listed[_limit];
        _limit += UserList.PageSize;
        if (click.Detail == 0) AfterRender("focus", $"user-{firstNew.UserId}");
    }

    // ---- Opening and closing

    private Task PickAsync(UserDetails user)
    {
        // The same user again closes the card.
        if (user == _open) return CloseAsync();
        Open(user);
        return Task.CompletedTask;
    }

    // One step in the history for the card, however many people are looked at.
    private void Open(UserDetails user) => Navigation.NavigateTo($"{_route}?user={user.UserId}", new NavigationOptions
    {
        ReplaceHistoryEntry = _open is not null,
        HistoryEntryState = _open is null ? _openedFromList : Navigation.HistoryEntryState,
    });

    private async Task CloseAsync()
    {
        // Going back takes a moment, and a second step back would leave the page.
        if (_open is null || _isClosing) return;
        _isClosing = true;
        if (Navigation.HistoryEntryState == _openedFromList) await JS.InvokeVoidAsync("history.back");
        else Navigation.NavigateTo(_route, replace: true);
    }

    private void Reach(UserDetails? user) => AfterRender("focus", user is null ? "search" : $"user-{user.UserId}");

    // The open card goes along with the arrow keys.
    private void Follow(UserDetails user)
    {
        if (_open is not null && user != _open) Open(user);
    }

    /// <summary>Escape goes back one step: the password, the search, the person.</summary>
    [JSInvokable]
    public async Task OnEscapeAsync(string from)
    {
        if (from == "password" && _isPasswordOpen) TogglePassword();
        else if (from == "search" && _search.Length > 0) ClearSearch();
        else await CloseAsync();
    }

    private async Task LoadProfileAsync(int userId)
    {
        // Opening somebody again tries again after a failure.
        _profiles.Remove(userId);
        _profiles[userId] = await Profiles.GetUser(userId);
        StateHasChanged();
    }

    // ---- What can be done with a person

    private Task CreateCodeAsync(UserDetails user, PricingLevel plan) => OnceAsync(UserPerson.GiftSpot(user, plan), async spot =>
    {
        GeneratedGiftCode? code = null;
        var isRefused = false;
        try
        {
            code = await GiftCodes.Generate(new(plan, user.Login[..Math.Min(user.Login.Length, _maxNoteLength)]));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to create a {Plan} gift code for user {UserId}", plan, user.UserId);
            isRefused = AdminSaveResult.IsRefusal((ex as HttpRequestException)?.StatusCode);
        }

        if (code is null)
        {
            Tell(spot, user, false, isRefused ? _notSaved : _codeNotConfirmed, isRefused ? () => CreateCodeAsync(user, plan) : null);
            return;
        }

        _codes[(user.UserId, plan)] = code;
        Tell(spot, user, true, $"Gift code for {plan} created.", () => RevokeCodeAsync(user, plan, code), focus: spot);
    });

    private Task RevokeCodeAsync(UserDetails user, PricingLevel plan, GeneratedGiftCode code) => OnceAsync(UserPerson.GiftSpot(user, plan), async spot =>
    {
        HttpStatusCode? status = null;
        try
        {
            using var response = await GiftCodes.Revoke(code.Details.Id);
            status = response.StatusCode;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to revoke gift code {GiftCodeId}", code.Details.Id);
        }

        var isRevoked = status is HttpStatusCode.OK or HttpStatusCode.NoContent;
        // In both cases nobody can use the code any more.
        if (isRevoked || status == HttpStatusCode.Conflict)
        {
            _codes.Remove((user.UserId, plan));
            Messages.Settle(About(CopySpot(user, plan)));
        }

        if (isRevoked) Tell(spot, user, true, null, focus: spot);
        else if (status == HttpStatusCode.Conflict)
            Tell(spot, user, false, "The code is no longer active, for example because it was already used. It cannot be undone.", focus: spot);
        else Tell(spot, user, false, AdminSaveResult.IsRefusal(status) ? "The code was not revoked and still works." : _revokeNotConfirmed, () => RevokeCodeAsync(user, plan, code), focus: spot);
    });

    private async Task CopyCodeAsync(UserDetails user, PricingLevel plan)
    {
        if (!_codes.TryGetValue((user.UserId, plan), out var code)) return;
        var text = "Code copied.";
        var copied = true;
        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", code.Code);
        }
        catch (JSException ex)
        {
            Logger.LogWarning(ex, "Could not copy a gift code to the clipboard");
            copied = false;
            text = "The code could not be copied. Select it and copy it yourself.";
        }

        Tell(CopySpot(user, plan), user, copied, text, copied ? null : () => CopyCodeAsync(user, plan));
    }

    private static string CopySpot(UserDetails user, PricingLevel plan) => $"copy-{UserPerson.GiftSpot(user, plan)}";

    private Task ToggleRoleAsync(UserDetails user) => ChangeRoleAsync(user, user.UserRole == UserRole.Admin ? UserRole.User : UserRole.Admin);

    private Task ChangeRoleAsync(UserDetails user, UserRole role, bool isUndo = false) => OnceAsync($"role-{user.UserId}", async spot =>
    {
        var previous = user.UserRole;
        var result = await Users.UpdateRole(user.UserId, role);
        if (result.IsSaved) user.UserRole = role;
        // No Try again: somebody else can have decided on the role since. The card offers the change anyway.
        if (!result.IsSaved) Tell(spot, user, false, Problem(result, _notConfirmed), focus: isUndo ? spot : null);
        else if (isUndo) Tell(spot, user, true, "Role change undone.", focus: spot);
        else Tell(spot, user, true, $"{user.Login} is {(role == UserRole.Admin ? "now" : "no longer")} an administrator.",
            () => ChangeRoleAsync(user, previous, isUndo: true));
    });

    private void TogglePassword()
    {
        _isPasswordOpen = !_isPasswordOpen;
        if (_isPasswordOpen) FocusPassword();
        else AfterRender("focus", $"password-{_shown!.UserId}");
    }

    private void FocusPassword() => AfterRender("focusForm");

    private Task SavePasswordAsync(UserDetails user, string password) => OnceAsync($"password-{user.UserId}", async spot =>
    {
        var result = await Users.UpdatePassword(user.UserId, password);
        if (result.IsSaved && user == _open) _isPasswordOpen = false;
        if (result.IsSaved) Tell(spot, user, true, $"New password saved for {user.Login}.", focus: spot);
        else
        {
            Tell(spot, user, false, Problem(result, _passwordNotConfirmed));
            if (user == _open && _isPasswordOpen) FocusPassword();
        }
    });

    private Task RemoveAsync(UserDetails user) => OnceAsync($"remove-{user.UserId}", async spot =>
    {
        // A user cannot be brought back, so this one asks.
        var dialog = await Dialogs.ShowAsync<RemoveUserDialog>(null, new DialogParameters<RemoveUserDialog> { { x => x.User, user } },
            new DialogOptions { CloseOnEscapeKey = true, CloseOnNavigation = true, MaxWidth = MaxWidth.ExtraSmall });
        if (await dialog.Result is not { Canceled: false } || user != _open || _isDisposed)
        {
            FocusOn(user, spot);
            return;
        }

        await RemoveConfirmedAsync(user, spot);
    });

    private async Task RemoveConfirmedAsync(UserDetails user, string spot)
    {
        var result = await Users.Remove(user.UserId);
        if (_isDisposed) return;
        if (!result.IsSaved)
        {
            Tell(spot, user, false, Problem(result, _notConfirmed), () => OnceAsync(spot, _ => RemoveConfirmedAsync(user, spot)), focus: spot);
            return;
        }

        var place = _listed.IndexOf(user);
        _users!.Remove(user);
        List();
        var next = _listed.Count == 0 ? "search" : $"user-{_listed[Math.Clamp(place, 0, Math.Min(_listed.Count, _limit) - 1)].UserId}";
        Tell(spot, user, true, $"{user.Login} removed.");
        if (user != _open) return;
        _focusAfterClosing = next;
        await CloseAsync();
    }

    private static string Problem(AdminSaveResult result, string notConfirmed) => result.IsUnknown ? notConfirmed : result.Reason ?? _notSaved;

    // A press on something that is still being saved does nothing.
    private async Task OnceAsync(string spot, Func<string, Task> save)
    {
        if (_isDisposed || !_busy.Add(spot)) return;
        try
        {
            StateHasChanged();
            await save(spot);
        }
        finally
        {
            _busy.Remove(spot);
            if (!_isDisposed) StateHasChanged();
        }
    }

    // Names the user, because the message stays when another card opens.
    private void Tell(string spot, UserDetails user, bool isSaved, string? text, Func<Task>? action = null, string? focus = null)
    {
        if (_isDisposed) return;
        if (text is not null)
        {
            if (!text.Contains(user.Login, StringComparison.Ordinal)) text = $"{user.Login}: {text}";
            Func<Task>? onPage = action is null ? null : () => OnPageAsync(action);
            if (isSaved) Messages.Show(text, onPage);
            else Messages.ShowError(text, onPage, About(spot));
        }
        if (isSaved) Messages.Settle(About(spot));
        if (user == _open) AfterRender("settle", isSaved, focus);
        else AfterRender("settle", null, null);
    }

    private static object About(string spot) => ("admin-user", spot);

    private Task OnPageAsync(Func<Task> action) => InvokeAsync(async () =>
    {
        if (_isDisposed) return;
        await action();
        if (!_isDisposed) StateHasChanged();
    });

    // Without the card of this user: whatever is open now, or the row. Nothing scrolls for that.
    private void FocusOn(UserDetails user, string spot)
    {
        if (user == _open) AfterRender("focus", spot);
        else AfterRender("focus", _open is null ? $"user-{user.UserId}" : "person", false);
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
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
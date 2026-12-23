using FinanceManager.Components.Features.Administration.Components.Users;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.GiftCodes;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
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
    private const string _notSaved = "Not saved. Nothing has changed. Try again.";
    private const int _maxNoteLength = 200;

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
    private UsersNotice? _notice;

    // What the script does once the page shows the change.
    private readonly Queue<(string Function, object?[] Args)> _afterRender = [];
    private string? _focusAfterClosing;

    [SupplyParameterFromQuery(Name = "user")] public int? UserId { get; set; }

    [Inject] public required AdministrationUsersHttpClient Users { get; set; }
    [Inject] public required GiftCodeHttpClient GiftCodes { get; set; }
    [Inject] public required IUserService Profiles { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required IDialogService Dialogs { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required IDateTimeProvider Clock { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required ILogger<AdminUsers> Logger { get; set; }

    protected override async Task OnInitializedAsync()
    {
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

    protected override void OnParametersSet()
    {
        _isClosing = false;
        if (_users is null) return;

        var user = _users.Find(user => user.UserId == UserId);
        // A link to a user who is gone leads to the list.
        if (user is null && UserId is not null) Navigation.NavigateTo(_route, replace: true);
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

    /// <summary>Escape goes back one step: the message, the password, the search, the person.</summary>
    [JSInvokable]
    public async Task OnEscapeAsync(string from)
    {
        if (from == "message" && _notice is UsersNotice notice)
        {
            _notice = null;
            AfterRender("focus", notice.Spot);
        }
        else if (from == "password" && _isPasswordOpen) TogglePassword();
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
        try
        {
            code = await GiftCodes.Generate(new(plan, user.Login[..Math.Min(user.Login.Length, _maxNoteLength)]));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to create a {Plan} gift code for user {UserId}", plan, user.UserId);
        }

        if (code is null)
        {
            Tell(false, new(_notSaved, spot));
            return;
        }

        _codes[(user.UserId, plan)] = code;
        Tell(true, new($"Gift code for {plan} created.", spot, () => RevokeCodeAsync(user, plan, code)), focus: spot);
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
        if (isRevoked || status == HttpStatusCode.Conflict) _codes.Remove((user.UserId, plan));
        Tell(isRevoked, isRevoked ? null : status == HttpStatusCode.Conflict
            ? new("The code is no longer active, for example because it was already used. It cannot be undone.", spot)
            : new("The code was not revoked and still works. Try again.", spot, () => RevokeCodeAsync(user, plan, code)), focus: spot);
    });

    private async Task CopyCodeAsync(UserDetails user, PricingLevel plan)
    {
        var text = "Code copied.";
        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", _codes[(user.UserId, plan)].Code);
        }
        catch (JSException ex)
        {
            Logger.LogWarning(ex, "Could not copy a gift code to the clipboard");
            text = "The code could not be copied. Select it and copy it yourself.";
        }

        Tell(true, new(text, UserPerson.GiftSpot(user, plan)));
    }

    private Task ToggleRoleAsync(UserDetails user) => ChangeRoleAsync(user, user.UserRole == UserRole.Admin ? UserRole.User : UserRole.Admin);

    private Task ChangeRoleAsync(UserDetails user, UserRole role, bool isUndo = false) => OnceAsync($"role-{user.UserId}", async spot =>
    {
        var previous = user.UserRole;
        var result = await Users.UpdateRole(user.UserId, role);
        if (result.IsSaved) user.UserRole = role;
        Tell(result.IsSaved, !result.IsSaved ? new(result.Reason ?? _notSaved, spot) : isUndo ? null
            : new($"{user.Login} is {(role == UserRole.Admin ? "now" : "no longer")} an administrator.", spot,
                () => ChangeRoleAsync(user, previous, isUndo: true)), focus: isUndo ? spot : null);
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
        if (result.IsSaved) Tell(true, new($"New password saved for {user.Login}.", spot), focus: spot);
        else
        {
            Tell(false, new(result.Reason ?? _notSaved, "password-form"));
            if (user == _open && _isPasswordOpen) FocusPassword();
        }
    });

    private Task RemoveAsync(UserDetails user) => OnceAsync($"remove-{user.UserId}", async spot =>
    {
        // A user cannot be brought back, so this one asks.
        var dialog = await Dialogs.ShowAsync<RemoveUserDialog>(null, new DialogParameters<RemoveUserDialog> { { x => x.User, user } },
            new DialogOptions { CloseOnEscapeKey = true, MaxWidth = MaxWidth.ExtraSmall });
        if (await dialog.Result is not { Canceled: false })
        {
            AfterRender("focus", spot);
            return;
        }

        var result = await Users.Remove(user.UserId);
        if (!result.IsSaved)
        {
            Tell(false, new(result.Reason ?? _notSaved, spot), focus: spot);
            return;
        }

        var place = _listed.IndexOf(user);
        _users!.Remove(user);
        List();
        var next = _listed.Count == 0 ? "search" : $"user-{_listed[Math.Clamp(place, 0, Math.Min(_listed.Count, _limit) - 1)].UserId}";
        Tell(true, new($"{user.Login} removed.", next));
        if (user != _open) return;
        _focusAfterClosing = next;
        await CloseAsync();
    });

    // A press on something that is still being saved does nothing.
    private async Task OnceAsync(string spot, Func<string, Task> save)
    {
        if (!_busy.Add(spot)) return;
        try
        {
            StateHasChanged();
            await save(spot);
        }
        finally
        {
            _busy.Remove(spot);
            StateHasChanged();
        }
    }

    // Shows the change first, then moves the focus, and only then places the message, so it cannot cover either.
    private void Tell(bool isSaved, UsersNotice? notice, string? focus = null)
    {
        _notice = notice;
        AfterRender("settle", isSaved, notice?.Spot, focus);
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
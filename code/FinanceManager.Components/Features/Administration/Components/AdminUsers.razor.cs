using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminUsers : ComponentBase
{
    private bool _isLoading = true;
    private string? _loadError;
    private int _recordsPerPage = 20;
    private int _pagesCount;
    private string _searchText = string.Empty;

    private readonly List<string> _errors = [];
    private IReadOnlyList<UserDetails> _allElements = [];
    private IReadOnlyList<UserDetails> _filteredElements = [];
    private IEnumerable<UserDetails> _pagedElements = [];

    [Inject] required public AdministrationUsersHttpClient AdministrationUsersHttpClient { get; set; }
    [Inject] required public IUserService UserService { get; set; }
    [Inject] required public IDialogService DialogService { get; set; }

    public int SelectedPage { get; set; } = 1;
    public MudTable<UserDetails>? Table { get; set; }

    protected override Task OnInitializedAsync() => LoadUsersAsync();

    private async Task LoadUsersAsync()
    {
        _isLoading = true;
        _loadError = null;
        try
        {
            var usersCount = await AdministrationUsersHttpClient.GetUsersCount()
                ?? throw new InvalidOperationException("The users count response was empty.");
            List<UserDetails> users = usersCount > 0
                ? await AdministrationUsersHttpClient.GetUsers(0, usersCount)
                : [];
            _allElements = users;
            ApplyFilter();
        }
        catch (Exception)
        {
            _loadError = "Unable to load users. Refresh the page to try again.";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task PageChanged(int i)
    {
        SelectedPage = i;
        _pagedElements = PageItems(i);
    }

    private void OnSearchChanged(string value)
    {
        _searchText = value ?? string.Empty;
        SelectedPage = 1;
        ApplyFilter();
    }

    private IEnumerable<UserDetails> PageItems(int page) =>
        _filteredElements.Skip((page - 1) * _recordsPerPage).Take(_recordsPerPage).ToList();

    private void ApplyFilter()
    {
        _filteredElements = string.IsNullOrWhiteSpace(_searchText)
            ? _allElements
            : _allElements.Where(item => item.Login.Contains(_searchText, StringComparison.OrdinalIgnoreCase) || item.UserId.ToString().Contains(_searchText) || item.PricingLevel.ToString().Contains(_searchText)).ToList();

        _pagesCount = _filteredElements.Count == 0 ? 0 : (int)Math.Ceiling((double)_filteredElements.Count / _recordsPerPage);

        if (_pagesCount == 0)
        {
            SelectedPage = 1;
            _pagedElements = [];
            return;
        }

        if (SelectedPage > _pagesCount)
            SelectedPage = _pagesCount;

        _pagedElements = PageItems(SelectedPage);
    }


    private async Task RemoveUser(UserDetails user)
    {
        var confirmed = await DialogService.ShowMessageBoxAsync("Remove user",
            $"Remove user \"{user.Login}\"? This permanently deletes the account and its transactions, dividends, alerts, insights, transaction rules and subscriptions. This cannot be undone.",
            yesText: "Remove", cancelText: "Cancel", options: new DialogOptions { CloseOnEscapeKey = true });
        if (confirmed != true) return;

        try
        {
            if (!await UserService.Delete(user.UserId))
            {
                _errors.Add($"Failed to delete user {user.UserId}");
                return;
            }
        }
        catch (AdministratorProtectedException ex)
        {
            _errors.Add(ex.Message);
            return;
        }

        _allElements = _allElements.Where(item => item.UserId != user.UserId).ToList();
        ApplyFilter();
        await LoadUsersAsync();
    }
}
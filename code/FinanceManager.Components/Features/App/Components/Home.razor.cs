using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.App.Components;

public partial class Home : ComponentBase
{
    private bool _isLoading;
    private bool _showWelcome;
    private bool _hasLoadingError;

    [Inject] public required ILogger<Home> Logger { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required TransactionPresenceCacheService TransactionPresence { get; set; }

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (_isLoading)
            return;

        _isLoading = true;
        _hasLoadingError = false;
        try
        {
            var loggedUser = await LoginService.GetLoggedUser();
            if (loggedUser is null)
            {
                Navigation.NavigateTo("login");
                return;
            }

            // A cached "has transactions" paints at once and is refreshed for the next visit, in case the last one was deleted
            // elsewhere. Anything else is checked first, so a first add shows the dashboard.
            if ((await TransactionPresence.GetCachedSnapshotAsync(loggedUser.UserId))?.HasTransactions == true)
            {
                _showWelcome = false;
                _ = RefreshForNextVisitAsync(loggedUser);
                return;
            }

            _showWelcome = !(await TransactionPresence.RefreshAsync(loggedUser)).HasTransactions;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to decide between the dashboard and the welcome page");
            _hasLoadingError = true;
        }
        finally
        {
            _isLoading = false;
        }
    }

    // Never changes what is on screen, whatever it finds.
    private async Task RefreshForNextVisitAsync(UserSession user)
    {
        try
        {
            await TransactionPresence.RefreshAsync(user);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not refresh whether the user has transactions");
        }
    }
}
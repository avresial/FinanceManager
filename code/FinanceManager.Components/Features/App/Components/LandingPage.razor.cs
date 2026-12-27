using Blazored.LocalStorage;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.App.Components;

public partial class LandingPage : ComponentBase
{
    private static readonly (string Name, PricingLevel Level, string Price)[] _plans =
    [
        ("Beginner", PricingLevel.Free, "Free"),
        ("Starter", PricingLevel.Basic, "Gift code"),
        ("Professional", PricingLevel.Premium, "Gift code"),
    ];

    private bool _isOpeningDemo;
    private string? _demoError;

    [Inject] public required ILocalStorageService LocalStorageService { get; set; }
    [Inject] public required NewVisitorsHttpClient NewVisitorsHttpClient { get; set; }
    [Inject] public required ILogger<LandingPage> Logger { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }

    protected override async Task OnInitializedAsync()
    {
        // Visit tracking must never block or break the landing page render.
        try
        {
            if (!await LocalStorageService.ContainKeyAsync("isThisFirstVisit") ||
                 await LocalStorageService.GetItemAsync<bool>("isThisFirstVisit"))
            {
                await LocalStorageService.SetItemAsync("isThisFirstVisit", false);
                await NewVisitorsHttpClient.AddVisit();
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to record first visit.");
        }
    }

    private async Task LogGuest()
    {
        if (_isOpeningDemo) return;

        _isOpeningDemo = true;
        _demoError = null;
        try
        {
            var result = await LoginService.Login("Guest", "GuestPassword");
            if (result.IsSuccess)
                Navigation.NavigateTo("");
            else
                _demoError = LoginFailureMessages.Demo(result);
        }
        finally
        {
            _isOpeningDemo = false;
        }
    }
}
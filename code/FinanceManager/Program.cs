using Blazored.LocalStorage;
using Blazored.SessionStorage;
using FinanceManager.Application;
using FinanceManager.Components;
using FinanceManager.Components.Shared.Services;
using FinanceManager.WebUi;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorizationCore();
// Top-right from 960 px up; app.css moves the same container to the bottom below that, where top-right
// covers the page header and its main action (#1185).
builder.Services.AddMudServices(config =>
    config.SnackbarConfiguration.PositionClass = $"{Defaults.Classes.Position.TopRight} fm-snackbar-location");
builder.Services.AddBlazoredLocalStorage();
builder.Services.AddBlazoredSessionStorage();

builder.Services.AddTransient<TokenRefreshRedirectHandler>();
builder.Services.AddTransient<PageActivityHandler>();
builder.Services.AddScoped(sp =>
{
    var handler = sp.GetRequiredService<TokenRefreshRedirectHandler>();
    handler.InnerHandler = new HttpClientHandler();
    var activityHandler = sp.GetRequiredService<PageActivityHandler>();
    activityHandler.InnerHandler = handler;
    return new HttpClient(activityHandler) { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
});

builder.Services.AddApplication().AddUIComponents();

await builder.Build().RunAsync();
using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Administration;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public sealed class AdminServiceKeysTests : IAsyncDisposable
{
    private readonly BunitContext _context = new();
    private UpdateServiceKeyRequest? _update;
    private bool _saveFails;
    private bool _maintenanceStatusFails;
    private readonly TaskCompletionSource<GeneratedMaintenanceKeyResponse> _generatedKey = new();
    private readonly Mock<IDialogService> _dialogs = new();

    [Fact]
    public void ListShowsMetadataAndTheProviderCardStartsWithAnEmptyPasswordField()
    {
        var page = Render();

        Assert.Equal(2, page.FindAll("button.service-row").Count);
        Assert.Contains("Saved", page.Find("[data-service=AlphaVantage]").TextContent);
        Assert.Empty(page.FindAll(".service-panel"));

        page.Find("[data-service=AlphaVantage]").Click();

        Assert.Empty(page.Find("input[type=password]").GetAttribute("value") ?? string.Empty);
        Assert.Equal("Alpha Vantage", page.Find("h2").TextContent);
    }

    [Fact]
    public async Task EditingOnlyTheAddressKeepsTheStoredKeyAndUpdatesAfterSave()
    {
        var page = Render();
        page.Find("[data-service=AlphaVantage]").Click();

        const string address = "https://new-prices.example.com/query";
        page.Find("input[value='https://prices.example.com/query']").Input(address);
        await page.Find("form").TriggerEventAsync("onsubmit", EventArgs.Empty);

        Assert.Equal(new UpdateServiceKeyRequest(address, null, true), _update);
        Assert.Contains("Saved", page.Find("[data-service=AlphaVantage]").TextContent);
        Assert.True(page.Find("button[type=submit]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task InvalidAddressDoesNotSendAnUpdate()
    {
        var page = Render();
        page.Find("[data-service=AlphaVantage]").Click();

        page.Find("input[value='https://prices.example.com/query']").Input("prices.example.com/query");
        await page.Find("form").TriggerEventAsync("onsubmit", EventArgs.Empty);

        Assert.Null(_update);
        Assert.Contains("Enter a full HTTP or HTTPS address.", page.Markup);
    }

    [Fact]
    public void UndoRestoresTheSavedAddressWithoutSendingAnUpdate()
    {
        var page = Render();
        page.Find("[data-service=AlphaVantage]").Click();

        const string address = "https://prices.example.com/query";
        page.Find($"input[value='{address}']").Input("https://new-prices.example.com/query");
        page.FindAll("button").Single(button => button.TextContent.Trim() == "Undo").Click();

        Assert.Equal(address, page.Find($"input[value='{address}']").GetAttribute("value"));
        Assert.Null(_update);
    }

    [Fact]
    public async Task FailedSaveKeepsTheDraftForRetry()
    {
        _saveFails = true;
        var page = Render();
        page.Find("[data-service=AlphaVantage]").Click();

        const string address = "https://new-prices.example.com/query";
        page.Find("input[value='https://prices.example.com/query']").Input(address);
        await page.Find("form").TriggerEventAsync("onsubmit", EventArgs.Empty);

        Assert.Single(page.FindAll($"input[value='{address}']"));
        Assert.False(page.Find("button[type=submit]").HasAttribute("disabled"));
    }

    [Fact]
    public void MaintenanceStatusCanBeRetriedWithoutBlockingProviderEditing()
    {
        _maintenanceStatusFails = true;
        var page = Render();

        page.Find("[data-service=AlphaVantage]").Click();
        Assert.Equal("Alpha Vantage", page.Find("h2").TextContent);

        page.Find("[data-service=maintenance]").Click();
        Assert.Contains("status: Unknown", page.Find("[data-service=maintenance]").GetAttribute("aria-label"));
        Assert.Contains("Could not load maintenance key status.", page.Find("[role=alert]").TextContent);
        Assert.Empty(page.FindAll("[data-testid=generate-maintenance-key]"));

        _maintenanceStatusFails = false;
        page.FindAll("button").Single(button => button.TextContent.Trim() == "Try again").Click();

        Assert.Contains("status: Off", page.Find("[data-service=maintenance]").GetAttribute("aria-label"));
        Assert.Single(page.FindAll("[data-testid=generate-maintenance-key]"));
    }

    [Fact]
    public void DecliningDiscardKeepsTheCurrentCardAndDraft()
    {
        _dialogs.Setup(x => x.ShowMessageBoxAsync("Discard changes?", "Your edits will be lost.",
            "Discard", null, "Keep editing", It.IsAny<DialogOptions>())).ReturnsAsync((bool?)null);
        var page = Render();
        page.Find("[data-service=AlphaVantage]").Click();
        page.Find("input[value='https://prices.example.com/query']").Input("https://draft.example.com");

        page.Find("[data-service=maintenance]").Click();

        Assert.Equal("Alpha Vantage", page.Find("h2").TextContent);
        Assert.Single(page.FindAll("input[value='https://draft.example.com']"));
        _dialogs.VerifyAll();
    }

    [Fact]
    public void CreatingAKeyGuardsReloadAndShowsTheKeyInAReadOnlyField()
    {
        const string key = "demo-key-shown-once";
        var page = Render();
        page.Find("[data-service=maintenance]").Click();
        Assert.False(ConfirmsReload());

        page.Find("[data-testid=generate-maintenance-key]").Click();
        Assert.True(ConfirmsReload());

        _generatedKey.SetResult(new(key, DateTimeOffset.UnixEpoch));

        page.WaitForAssertion(() =>
        {
            var field = page.Find("[data-testid=generated-maintenance-key] textarea");
            Assert.True(field.HasAttribute("readonly"));
            Assert.Equal(key, field.GetAttribute("value") ?? field.TextContent);
        });
        Assert.True(ConfirmsReload());

        page.FindAll("button").Single(button => button.TextContent.Trim() == "Done").Click();
        Assert.DoesNotContain(key, page.Markup);
        Assert.False(ConfirmsReload());

        bool ConfirmsReload() => page.FindComponent<NavigationLock>().Instance.ConfirmExternalNavigation;
    }

    private IRenderedComponent<AdminServiceKeys> Render()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = _context.JSInterop.SetupModule("./_content/FinanceManager.Components/Features/Administration/Components/AdminServiceKeys.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        _context.Services.AddMudServices();
        _context.Services.AddSingleton(_dialogs.Object);
        _context.AddStatusMessages();
        var client = new HttpClient(new Handler(RespondAsync)) { BaseAddress = new("http://localhost/") };
        _context.Services.AddSingleton(new AdminServiceKeysHttpClient(client));
        _context.Services.AddSingleton(new AdminMaintenanceKeyHttpClient(client));
        return _context.Render<AdminServiceKeys>();
    }

    private async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request)
    {
        switch (request.RequestUri!.AbsolutePath)
        {
            case "/api/admin/service-keys":
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new ExternalServicesResponse(
                    [
                        new("AlphaVantage", "Alpha Vantage", "Stock prices", "https://docs.example.com/",
                            "https://prices.example.com/query", HasApiKey: true, IsEnabled: true)
                    ]))
                };
            case "/api/admin/service-keys/AlphaVantage" when request.Method == HttpMethod.Put:
                _update = await request.Content!.ReadFromJsonAsync<UpdateServiceKeyRequest>();
                return new(_saveFails ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
            case "/api/admin/maintenance-key" when _maintenanceStatusFails:
                return new(HttpStatusCode.ServiceUnavailable);
            case "/api/admin/maintenance-key" when request.Method == HttpMethod.Post:
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(await _generatedKey.Task) };
            case "/api/admin/maintenance-key":
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new MaintenanceKeyStatusResponse(false, null)) };
            default:
                return new(HttpStatusCode.NotFound);
        }
    }

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
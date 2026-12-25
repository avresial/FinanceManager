using Bunit;
using FinanceManager.Components.Features.Administration.Components.Assets;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration;

[Trait("Category", "Unit")]
public sealed class AssetInspectorTests
{
    [Fact]
    public async Task AttentionRowFocusesItsOwnListingAndUsesOneAtomicReplacementRequest()
    {
        var before = Asset();
        var after = Asset();
        after.Listings[1].MarketDataSymbols[0].IsEnabled = false;
        after.Listings[1].MarketDataSymbols[0].IsPrimary = false;
        var active = new MarketDataSymbolDto
        {
            Id = 15,
            AssetListingId = 12,
            Provider = MarketDataProvider.AlphaVantage,
            Symbol = "INK.NEW",
            Currency = "EUR",
            IsPrimary = true
        };
        after.Listings[1].MarketDataSymbols.Add(active);
        var writes = new List<string>();
        var item = new IncompleteAssetItem(1, before.Name, 12, "INK", "XINK", "EUR", 0, "Provider rejected the old mapping.",
            false, false, false, false, false, true, true);
        using var handler = new Handler(async (request, ct) =>
        {
            var uri = request.RequestUri!;
            if (request.Method != HttpMethod.Get)
            {
                writes.Add($"{request.Method} {uri.PathAndQuery}");
                Assert.Equal("INK.NEW", (await request.Content!.ReadFromJsonAsync<MarketDataSymbolDto>(ct))!.Symbol);
                return Json(active);
            }
            if (uri.AbsolutePath.EndsWith("/incomplete"))
                return Json(new IncompleteAssetPage(writes.Count == 0 ? [item] : [], writes.Count == 0 ? 1 : 0, 1, 20));
            if (uri.AbsolutePath.EndsWith("/GetAll")) return Json(Array.Empty<object>());
            return Json(after);
        });
        await using var context = Setup(handler);
        IRenderedComponent<AssetInspector>? card = null;
        card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, before).Add(x => x.Entry, item)
            .Add(x => x.AssetChanged, (AssetDto saved) => card!.Render(p => p.Add(x => x.Asset, saved).Add(x => x.Entry, item))));
        card.WaitForAssertion(() => Assert.Contains("Provider rejected the old mapping.", card.Markup));
        card.Find(".asset-symbol input:not([type=checkbox])").Input("INK.NEW");
        Button(card, "Check and save").Click();

        card.WaitForAssertion(() =>
        {
            Assert.Equal(["POST /api/admin/assets/incomplete/listings/12/symbols?replaceSymbolId=14"], writes);
            Assert.Contains("Recent price found. Price source saved.", context.Services.GetRequiredService<StatusMessages>().Current!.Text);
            Assert.Contains("INK.NEW", card.Markup);
            Assert.Contains("Source history", card.Markup);
        });
    }

    [Fact]
    public async Task LostDetailsResponseKeepsDraftWhenStoredFieldsDisagree()
    {
        var asset = Asset();
        using var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Put) throw new HttpRequestException("Response lost");
            if (request.RequestUri!.AbsolutePath.EndsWith("/GetAll")) return Task.FromResult(Json(Array.Empty<object>()));
            if (request.RequestUri.AbsolutePath.EndsWith("/incomplete")) return Task.FromResult(Json(new IncompleteAssetPage([], 0, 1, 20)));
            return Task.FromResult(Json(asset));
        });
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, asset));
        Button(card, "Edit details").Click();
        card.Find("label input[required]").Input("Revised Inkfen");
        Button(card, "Save").Click();

        card.WaitForAssertion(() =>
        {
            Assert.Contains("Couldn’t confirm the change", context.Services.GetRequiredService<StatusMessages>().Current!.Text);
            Assert.Equal("Revised Inkfen", card.Find("label input[required]").GetAttribute("value"));
            Assert.DoesNotContain("Asset details saved", context.Services.GetRequiredService<StatusMessages>().Current!.Text);
        });
    }

    [Fact]
    public async Task DiscoveryShowsUnknownExchangeInTheSameList()
    {
        using var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(new InstrumentDiscoveryResultDto[]
                {
                    new() { Ticker = "KNOWN", ExchangeMic = "XINK", ExchangeName = "Ink Exchange", TradingCurrency = "EUR" },
                    new() { Ticker = "UNKNOWN", TradingCurrency = "USD" }
                }));
            if (request.RequestUri!.AbsolutePath.EndsWith("/GetAll")) return Task.FromResult(Json(Array.Empty<object>()));
            return Task.FromResult(Json(new IncompleteAssetPage([], 0, 1, 20)));
        });
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()));
        Button(card, "Find listings").Click();

        card.WaitForAssertion(() =>
        {
            var results = card.FindAll(".asset-editing .asset-line-button");
            Assert.Equal(2, results.Count);
            Assert.Contains("Missing exchange", results[1].TextContent);
        });
    }

    [Fact]
    public async Task FoundPenceListingIsSavedWithThePenceMultiplierThroughTheCheckedEndpoint()
    {
        AssetListingDto? sent = null;
        string? path = null;
        using var handler = new Handler(async (request, ct) =>
        {
            var uri = request.RequestUri!.AbsolutePath;
            if (uri.EndsWith("/discovery/listings"))
                return Json(new InstrumentDiscoveryResultDto[] { new() { Ticker = "INKP", ExchangeMic = "XLIN", ExchangeName = "Lin Exchange", TradingCurrency = "GBX" } });
            if (request.Method == HttpMethod.Post)
            {
                path = uri;
                sent = await request.Content!.ReadFromJsonAsync<AssetListingDto>(ct);
                return Json(sent);
            }
            return Read(uri, Asset());
        });
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()));
        Button(card, "Find listings").Click();
        card.WaitForElement(".asset-editing .asset-line-button").Click();
        Button(card, "Save").Click();

        card.WaitForAssertion(() => Assert.Equal(0.01m, sent?.PriceMultiplier));
        Assert.Equal("GBX", sent!.TradingCurrency);
        Assert.Equal("/api/admin/assets/discovery/1/listings", path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CasingCorrectionReplacesTheOldSource(bool databaseIgnoresCase)
    {
        var after = Asset();
        var old = after.Listings[1].MarketDataSymbols[0];
        if (databaseIgnoresCase)
            old.Symbol = "ink.old";
        else
        {
            old.IsEnabled = old.IsPrimary = false;
            after.Listings[1].MarketDataSymbols.Add(new() { Id = 15, AssetListingId = 12, Provider = old.Provider, Symbol = "ink.old", Currency = "EUR", IsPrimary = true });
        }
        string? query = null;
        using var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Get) return Task.FromResult(Read(request.RequestUri!.AbsolutePath, after));
            query = request.RequestUri!.Query;
            return Task.FromResult(Json(after.Listings[1].MarketDataSymbols[^1]));
        });
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()));
        card.FindAll(".asset-line-button")[1].Click();
        card.FindAll(".asset-editing .asset-line-button")[0].Click();
        card.Find(".asset-symbol input:not([type=checkbox])").Input("ink.old");
        Button(card, "Check and save").Click();

        card.WaitForAssertion(() => Assert.Contains("Recent price found. Price source saved.", context.Services.GetRequiredService<StatusMessages>().Current!.Text));
        Assert.Equal("?replaceSymbolId=14", query);
    }

    [Fact]
    public async Task ReplacementIsConfirmedWhenAnotherEnabledSourceKeepsPrimary()
    {
        MarketDataSymbolDto Other() => new() { Id = 15, AssetListingId = 12, Provider = MarketDataProvider.TwelveData, Symbol = "INK.B", Currency = "EUR", IsPrimary = true };
        var before = Asset();
        before.Listings[1].MarketDataSymbols.Add(Other());
        var after = Asset();
        after.Listings[1].MarketDataSymbols[0].IsEnabled = after.Listings[1].MarketDataSymbols[0].IsPrimary = false;
        after.Listings[1].MarketDataSymbols.AddRange([Other(),
            new() { Id = 16, AssetListingId = 12, Provider = MarketDataProvider.AlphaVantage, Symbol = "INK.NEW", Currency = "EUR" }]);
        using var handler = new Handler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Read(request.RequestUri!.AbsolutePath, after) : Json(after.Listings[1].MarketDataSymbols[^1])));
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, before));
        card.FindAll(".asset-line-button")[1].Click();
        card.FindAll(".asset-editing .asset-line-button")[0].Click();
        card.Find(".asset-symbol input:not([type=checkbox])").Input("INK.NEW");
        Button(card, "Check and save").Click();

        card.WaitForAssertion(() => Assert.Contains("Recent price found. Price source saved.", context.Services.GetRequiredService<StatusMessages>().Current!.Text));
    }

    [Fact]
    public async Task InvalidFieldsAreMarkedUntilCorrected()
    {
        using var handler = new Handler((request, _) => Task.FromResult(Read(request.RequestUri!.AbsolutePath, Asset())));
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()));
        Button(card, "＋ Add listing").Click();
        Button(card, "Save").Click();

        Assert.Equal(4, card.FindAll("[aria-invalid=true]").Count);
        var ticker = card.Find("input[aria-invalid=true]");
        Assert.Equal("Enter the ticker.", card.Find($"#{ticker.GetAttribute("aria-describedby")}").TextContent);
        ticker.Input("INKQ");
        Assert.Equal(3, card.FindAll("[aria-invalid=true]").Count);
        card.Find("select[aria-invalid=true]").Change("GBX");
        Assert.Empty(card.FindAll("select[aria-invalid]"));
        Assert.Empty(card.FindAll("select[aria-describedby]"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "The server couldn’t save the change. The saved data is unchanged.")]
    [InlineData(HttpStatusCode.GatewayTimeout, "Couldn’t confirm the change")]
    [InlineData(null, "Couldn’t confirm the change")]
    public async Task FailedSaveOnlyClaimsUnsavedWhenTheServerAnswered(HttpStatusCode? answer, string expected)
    {
        using var handler = new Handler((request, _) => request.Method == HttpMethod.Get
            ? Task.FromResult(Read(request.RequestUri!.AbsolutePath, Asset()))
            : answer is HttpStatusCode status ? Task.FromResult(new HttpResponseMessage(status)) : throw new HttpRequestException("Response lost"));
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()));
        Button(card, "Edit details").Click();
        card.Find("label input[required]").Input("Revised Inkfen");
        Button(card, "Save").Click();

        card.WaitForAssertion(() => Assert.Contains(expected, context.Services.GetRequiredService<StatusMessages>().Current!.Text));
    }

    [Fact]
    public async Task NothingCanBeEditedWhileALostSaveIsConfirmedAgain()
    {
        var after = Asset();
        after.Name = "Revised Inkfen";
        var readsFail = false;
        TaskCompletionSource? reading = null;
        using var handler = new Handler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                readsFail = true;
                throw new HttpRequestException("Response lost");
            }

            if (!path.EndsWith("/assets/1")) return Read(path, after);
            if (readsFail) return new(HttpStatusCode.InternalServerError);
            if (reading is not null) await reading.Task;
            return Json(after);
        });
        await using var context = Setup(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        List<bool> busy = [];
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()).Add(x => x.BusyChanged, (bool value) => busy.Add(value)));
        await Button(card, "Edit details").ClickAsync(new());
        card.Find("label input[required]").Input("Revised Inkfen");
        await Button(card, "Save").ClickAsync(new());
        Assert.Equal("Couldn’t reload the asset to confirm the change.", messages.Current?.Text);
        busy.Clear();

        readsFail = false;
        reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var press = card.InvokeAsync(messages.PressAsync);
        card.WaitForAssertion(() => Assert.Equal([true], busy));
        Assert.True(card.Find("fieldset").HasAttribute("disabled"));

        reading.SetResult();
        await press;
        Assert.Equal([true, false], busy);
        Assert.Empty(card.FindAll("label input[required]"));
    }

    [Fact]
    public async Task RefusedSaveAfterAHeldDeleteSaysThatNothingChanged()
    {
        var stored = Asset();
        using var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Get) return Task.FromResult(Read(request.RequestUri!.AbsolutePath, stored));
            if (request.Method != HttpMethod.Delete) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            stored.Listings.RemoveAll(listing => listing.Id == 11);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        await using var context = Setup(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        IRenderedComponent<AssetInspector> card = default!;
        card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset())
            .Add(x => x.AssetChanged, (AssetDto changed) => card.Render(next => next.Add(x => x.Asset, changed))));
        card.FindAll("button").First(button => button.TextContent.Contains("INKA")).Click();
        await Button(card, "Edit listing").ClickAsync(new());
        await Button(card, "Delete listing").ClickAsync(new());

        await Button(card, "Edit details").ClickAsync(new());
        card.Find("label input[required]").Input("Revised Inkfen");
        await Button(card, "Save").ClickAsync(new());

        card.WaitForAssertion(() => Assert.Equal("The server couldn’t save the change. The saved data is unchanged.", messages.Current?.Text));
    }

    [Fact]
    public async Task FailedCurrencyListIsToldInTheEditorUntilItLoads()
    {
        var fails = true;
        using var handler = new Handler((request, _) => Task.FromResult(fails && request.RequestUri!.AbsolutePath.EndsWith("/GetAll")
            ? new(HttpStatusCode.InternalServerError) : Read(request.RequestUri!.AbsolutePath, Asset())));
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()));
        Assert.Empty(card.FindAll("[role=alert]"));

        await Button(card, "Edit details").ClickAsync(new());
        card.Find("label input[required]").Input("Revised Inkfen");
        Assert.Contains("Couldn’t load the configured currencies.", card.Find("[role=alert]").TextContent);

        fails = false;
        await Button(card, "Try again").ClickAsync(new());
        Assert.Empty(card.FindAll("[role=alert]"));
        Assert.Equal("Revised Inkfen", card.Find("label input[required]").GetAttribute("value"));
    }

    [Fact]
    public async Task RefusedSourceSaveDoesNotMakeAnUntouchedDraftDirty()
    {
        List<bool> dirty = [];
        var asset = Asset();
        asset.Listings[1].MarketDataSymbols[0].Currency = null;
        using var handler = new Handler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Read(request.RequestUri!.AbsolutePath, asset)
            : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("No positive recent price returned.") }));
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, asset).Add(x => x.DirtyChanged, (bool value) => dirty.Add(value)));
        card.FindAll(".asset-line-button")[1].Click();
        card.FindAll(".asset-editing .asset-line-button")[0].Click();
        Button(card, "Check and save").Click();
        card.WaitForAssertion(() => Assert.Contains("No positive recent price returned.", context.Services.GetRequiredService<StatusMessages>().Current!.Text));
        Button(card, "Cancel").Click();

        card.WaitForAssertion(() => Assert.Empty(card.FindAll(".asset-symbol")));
        Assert.DoesNotContain(true, dirty);
    }

    [Fact]
    public async Task ClearedSourceCurrencyIsConfirmedAsSaved()
    {
        var before = Asset();
        before.Listings[1].MarketDataSymbols[0].Provider = MarketDataProvider.Manual;
        var after = Asset();
        after.Listings[1].MarketDataSymbols[0].Provider = MarketDataProvider.Manual;
        after.Listings[1].MarketDataSymbols[0].Currency = null;
        using var handler = new Handler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Read(request.RequestUri!.AbsolutePath, after) : new HttpResponseMessage(HttpStatusCode.NoContent)));
        await using var context = Setup(handler);
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, before));
        card.FindAll(".asset-line-button")[1].Click();
        card.FindAll(".asset-editing .asset-line-button")[0].Click();
        card.FindAll(".asset-symbol select")[1].Change("");
        Button(card, "Save").Click();

        card.WaitForAssertion(() => Assert.Contains("Price source saved.", context.Services.GetRequiredService<StatusMessages>().Current!.Text));
    }

    [Theory]
    [InlineData("transactions", "Deletion blocked by investment transactions.")]
    [InlineData("dividends", "Deletion blocked by dividend payments.")]
    [InlineData("saved-prices", "Deletion blocked by saved prices.")]
    [InlineData("last-listing", "An asset must keep at least one listing.")]
    [InlineData("concurrent-change", "Another change was made at the same moment. Reload the asset and try again.")]
    public async Task BlockedAssetDeletionNamesTheReason(string reason, string expected)
    {
        using var handler = new Handler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Read(request.RequestUri!.AbsolutePath, Asset())
            : new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { status = 409, reason }) }));
        await using var context = Setup(handler, Confirming());
        var deleted = false;
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()).Add(x => x.Deleted, (long _) => { deleted = true; }));
        Button(card, "Delete asset").Click();

        card.WaitForAssertion(() => Assert.Equal(expected, context.Services.GetRequiredService<StatusMessages>().Current!.Text));
        Assert.False(deleted);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        Assert.Equal("Try again", messages.Current?.ActionName);
        await card.InvokeAsync(messages.PressAsync);
        Assert.Equal(expected, messages.Current?.Text);
    }

    [Fact]
    public async Task ConfirmedAssetDeletionIsReported()
    {
        var gone = false;
        using var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Delete) gone = true;
            return Task.FromResult(request.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : gone && request.RequestUri!.AbsolutePath.EndsWith("/assets/1") ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Read(request.RequestUri!.AbsolutePath, Asset()));
        });
        await using var context = Setup(handler, Confirming());
        var deleted = false;
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, Asset()).Add(x => x.Deleted, (long _) => { deleted = true; }));
        Button(card, "Delete asset").Click();

        card.WaitForAssertion(() => Assert.True(deleted));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ListingDeleteCanBeUndoneAndStillSendsIfThePageCloses(HttpStatusCode deleteResponse)
    {
        var requests = 0;
        var asset = Asset();
        using var handler = new Handler((request, _) =>
        {
            if (request.Method != HttpMethod.Delete)
                return Task.FromResult(Read(request.RequestUri!.AbsolutePath, asset));
            requests++;
            return Task.FromResult(new HttpResponseMessage(deleteResponse));
        });
        await using var context = Setup(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, asset));

        void DeleteListing()
        {
            card.FindAll("button").First(button => button.TextContent.Contains("INKA")).Click();
            Button(card, "Edit listing").Click();
            Button(card, "Delete listing").Click();
        }

        DeleteListing();
        Assert.True(messages.IsDeleted(("admin-asset-listing", 11L)));
        Assert.Equal(0, requests);

        await card.InvokeAsync(messages.PressAsync);
        Assert.False(messages.IsDeleted(("admin-asset-listing", 11L)));
        Assert.Equal(0, requests);

        DeleteListing();
        await context.DisposeComponentsAsync();
        messages.LeavePage();
        Assert.Equal("Undo", messages.Current?.ActionName);
        Assert.True(await messages.SendDeletesAsync());
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task FailedReloadAfterADeleteCanBeTriedAgainWithoutDeletingAgain()
    {
        var (deletions, fails) = (0, false);
        var asset = Asset();
        using var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Delete) deletions++;
            return Task.FromResult(request.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : fails ? new(HttpStatusCode.ServiceUnavailable) : Read(request.RequestUri!.AbsolutePath, asset));
        });
        await using var context = Setup(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        AssetDto? shown = null;
        var card = context.Render<AssetInspector>(p => p.Add(x => x.Asset, asset).Add(x => x.AssetChanged, current => shown = current));
        card.FindAll("button").First(button => button.TextContent.Contains("INKA")).Click();
        Button(card, "Edit listing").Click();
        Button(card, "Delete listing").Click();

        fails = true;
        await card.InvokeAsync(() => messages.SendDeletesAsync());
        Assert.Equal("Deleted, but the asset couldn’t be reloaded.", messages.Current?.Text);

        fails = false;
        await card.InvokeAsync(messages.PressAsync);
        Assert.Equal((1, 1L), (deletions, shown?.Id));
        Assert.Null(messages.Current);
    }

    private static HttpResponseMessage Read(string path, AssetDto asset) =>
        path.EndsWith("/GetAll") ? Json(Array.Empty<object>())
        : path.EndsWith("/incomplete") ? Json(new IncompleteAssetPage([], 0, 1, 20))
        : Json(asset);

    private static IDialogService Confirming()
    {
        var dialogs = new Mock<IDialogService>();
        dialogs.Setup(x => x.ShowMessageBoxAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<DialogOptions>())).ReturnsAsync(true);
        return dialogs.Object;
    }

    private static AssetDto Asset() => new()
    {
        Id = 1,
        Name = "Inkfen Water",
        Isin = "ZZ9400000010",
        Type = AssetType.Stock,
        Listings =
        [
            new() { Id = 11, AssetId = 1, Ticker = "INKA", ExchangeMic = "XINA", TradingCurrency = "USD" },
            new()
            {
                Id = 12, AssetId = 1, Ticker = "INK", ExchangeMic = "XINK", TradingCurrency = "EUR",
                MarketDataSymbols = [new()
                {
                    Id = 14, AssetListingId = 12, Provider = MarketDataProvider.AlphaVantage,
                    Symbol = "INK.OLD", Currency = "EUR", IsPrimary = true
                }]
            }
        ]
    };

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<AssetInspector> card, string name) =>
        card.FindAll("button").Single(button => button.TextContent.Trim() == name);

    private static BunitContext Setup(HttpMessageHandler handler, IDialogService? dialogs = null)
    {
        var context = new BunitContext();
        context.AddStatusMessages();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        if (dialogs is not null)
            context.Services.AddSingleton(dialogs);
        var http = new HttpClient(handler) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new AssetHttpClient(http, NullLogger<AssetHttpClient>.Instance));
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        return context;
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
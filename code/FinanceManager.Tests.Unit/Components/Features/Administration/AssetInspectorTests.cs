using Bunit;
using FinanceManager.Components.Features.Administration.Components.Assets;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
            Assert.Contains("Recent price found. Price source saved.", card.Markup);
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
            Assert.Contains("Couldn’t confirm the change", card.Markup);
            Assert.Equal("Revised Inkfen", card.Find("label input[required]").GetAttribute("value"));
            Assert.DoesNotContain("Asset details saved", card.Markup);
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

    private static BunitContext Setup(HttpMessageHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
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
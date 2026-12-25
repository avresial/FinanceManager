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
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration;

[Trait("Category", "Unit")]
public sealed class AssetAddCardTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostCreateResponseRequiresMatchingMetadataAndListingGraph(bool mismatch)
    {
        var result = new InstrumentDiscoveryResultDto
        {
            DisplayName = "Lunafold Orchard",
            Ticker = "LUNA",
            ExchangeMic = "XQVA",
            ExchangeName = "Quill Exchange",
            Isin = "ZZ9400000042",
            TradingCurrency = "EUR",
            ProviderSymbol = "LUNA.QV",
            Source = "Combined"
        };
        AssetDto? stored = null;
        using var handler = new Handler(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/api/Currency/GetAll" => Json(Array.Empty<object>()),
                "/api/admin/assets/discovery/search" => Json(new[] { result }),
                "/api/admin/assets/discovery/draft" => Json(new AdminAssetDraftDto
                {
                    Asset = new() { Name = result.DisplayName, Type = AssetType.Stock, Isin = result.Isin },
                    Listings = [result]
                }),
                "/api/admin/assets/discovery/create" => await LoseResponseAsync(request, ct),
                "/api/admin/assets" => Json(stored is null ? [] : new[] { new AssetDto { Id = stored.Id, Name = stored.Name, Isin = stored.Isin } }),
                "/api/admin/assets/2" => Json(stored),
                _ => new(HttpStatusCode.NotFound)
            };
        });

        async Task<HttpResponseMessage> LoseResponseAsync(HttpRequestMessage request, CancellationToken ct)
        {
            stored = (await request.Content!.ReadFromJsonAsync<AssetDto>(ct))!;
            stored.Id = 2;
            if (mismatch)
                stored.Listings[0].TradingCurrency = "USD";
            throw new HttpRequestException("Response lost");
        }

        await using var context = Setup(handler);
        AssetDto? created = null;
        List<bool> dirty = [];
        var card = context.Render<AssetAddCard>(p => p.Add(x => x.Catalog, Array.Empty<AssetDto>())
            .Add(x => x.OnCreated, (AssetDto saved) => { created = saved; })
            .Add(x => x.DirtyChanged, (bool changed) => dirty.Add(changed)));

        card.Find("input").Input("Lunafold");
        Button(card, "Search").Click();
        card.WaitForAssertion(() => Assert.Contains("Lunafold Orchard", card.Markup));
        Button(card, "Choose").Click();
        Assert.Empty(card.FindAll(".asset-add-listing-fields"));
        Assert.Contains("LUNA.QV", card.Find(".asset-add-review-row").TextContent);
        Button(card, "Edit").Click();
        Assert.Equal("EUR", card.Find(".asset-add-listing-fields select").GetAttribute("value"));
        Button(card, "Done").Click();
        Assert.DoesNotContain(true, dirty);

        Button(card, "Create asset").Click();

        if (mismatch)
        {
            card.WaitForAssertion(() => Assert.Contains("couldn't confirm whether the asset was saved", context.Services.GetRequiredService<StatusMessages>().Current!.Text));
            Assert.True(card.Find("form > fieldset").HasAttribute("disabled"));
            Button(card, "Review asset").Click();
            Assert.False(card.Find("form > fieldset").HasAttribute("disabled"));
            Assert.Contains("LUNA · XQVA · EUR", card.Find(".asset-add-review-row").TextContent);
            Assert.Null(created);
            Assert.DoesNotContain(true, dirty);
            card.Find(".asset-add-review-row input").Change(false);
            Assert.Equal([true], dirty);
        }
        else
        {
            card.WaitForAssertion(() => Assert.Equal(2, created?.Id));
        }
    }

    [Fact]
    public async Task MissingFieldsAreMarkedAtTheirInputsUntilCorrected()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(Array.Empty<object>())));
        await using var context = Setup(handler);
        var card = context.Render<AssetAddCard>(p => p.Add(x => x.Catalog, Array.Empty<AssetDto>()));
        Button(card, "Enter manually").Click();
        Button(card, "Create asset").Click();

        Assert.Equal(5, card.FindAll("[aria-invalid=true]").Count);
        Assert.Contains("Fix the marked fields.", card.Find(".asset-add-foot").TextContent);
        var name = card.Find("input[aria-invalid=true]");
        Assert.Equal("Enter a name.", card.Find($"#{name.GetAttribute("aria-describedby")}").TextContent);
        name.Input("Lunafold Orchard");
        Assert.Equal(4, card.FindAll("[aria-invalid=true]").Count);
    }

    [Theory]
    [InlineData("QQ1234567890", null, "isin")]
    [InlineData(null, "BBGQUILL0001", "share-class-figi")]
    public void KnownAssetIsMarkedAtTheIdentifierThatMatched(string? isin, string? figi, string expected)
    {
        var draft = new AssetAddDraft();
        draft.Details.Name = "Lunafold Orchard";
        draft.Details.Isin = isin;
        draft.Details.ShareClassFigi = figi;

        var issues = AssetAddValidator.Validate(draft, [new AssetDto { Id = 1, Isin = "QQ1234567890", ShareClassFigi = "BBGQUILL0001" }]);

        Assert.Equal(expected, Assert.Single(issues, x => x.Message.StartsWith("This asset already exists.")).Field);
    }

    [Fact]
    public async Task UnconfirmedCreateKeepsTypedValuesProtected()
    {
        using var handler = new Handler((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/create")
            ? throw new HttpRequestException("Response lost")
            : Task.FromResult(Json(Array.Empty<object>())));
        await using var context = Setup(handler);
        List<bool> dirty = [];
        var card = context.Render<AssetAddCard>(p => p.Add(x => x.Catalog, Array.Empty<AssetDto>())
            .Add(x => x.DirtyChanged, (bool changed) => dirty.Add(changed)));
        Button(card, "Enter manually").Click();
        Button(card, "Create asset").Click();
        foreach (var value in new[] { "Lunafold Orchard", "LUNA", "XQVA", "Quill Exchange" })
            card.Find("input[aria-invalid=true]").Input(value);
        card.Find(".asset-add-listing-fields select").Change("GBX");
        Button(card, "Create asset").Click();

        card.WaitForAssertion(() => Assert.Contains("couldn't confirm whether the asset was saved", context.Services.GetRequiredService<StatusMessages>().Current!.Text));
        Assert.Equal([true], dirty);
    }

    [Fact]
    public async Task CreateTriedAgainSendsWhatIsTypedNow()
    {
        List<string> sent = [];
        using var handler = new Handler(async (request, ct) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/create")) return Json(Array.Empty<object>());
            var asset = (await request.Content!.ReadFromJsonAsync<AssetDto>(ct))!;
            sent.Add(asset.Name);
            return new(HttpStatusCode.BadRequest) { Content = new StringContent("Invented reason.") };
        });
        await using var context = Setup(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var card = await SubmitManually(context);
        card.WaitForAssertion(() => Assert.Equal("Try again", messages.Current?.ActionName));

        card.Find("input[value='Lunafold Orchard']").Input("Lunafold Meadow");
        await card.InvokeAsync(messages.PressAsync);

        card.WaitForAssertion(() => Assert.Equal(["Lunafold Orchard", "Lunafold Meadow"], sent));
    }

    [Fact]
    public async Task CreateThatFailedBeforeItWasSentSendsWhatIsTypedNow()
    {
        var catalogFails = true;
        List<string> sent = [];
        using var handler = new Handler(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/admin/assets") && catalogFails) return new(HttpStatusCode.InternalServerError);
            if (!path.EndsWith("/create")) return Json(Array.Empty<object>());
            sent.Add((await request.Content!.ReadFromJsonAsync<AssetDto>(ct))!.Name);
            return new(HttpStatusCode.BadRequest) { Content = new StringContent("Invented reason.") };
        });
        await using var context = Setup(handler);
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var card = await SubmitManually(context);
        card.WaitForAssertion(() => Assert.Equal("Try again", messages.Current?.ActionName));

        card.Find("input[value='Lunafold Orchard']").Input("Lunafold Meadow");
        catalogFails = false;
        await card.InvokeAsync(messages.PressAsync);

        card.WaitForAssertion(() => Assert.Equal(["Lunafold Meadow"], sent));
    }

    [Fact]
    public async Task UnconfirmedCreateCanBeCheckedAgainOnTheCard()
    {
        AssetDto? stored = null;
        var isStored = false;
        var creations = 0;
        using var handler = new Handler(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/create"))
            {
                creations++;
                stored = (await request.Content!.ReadFromJsonAsync<AssetDto>(ct))!;
                stored.Id = 2;
                throw new HttpRequestException("Response lost");
            }

            return path switch
            {
                "/api/admin/assets" when isStored => Json(new[] { stored }),
                "/api/admin/assets/2" when isStored => Json(stored),
                _ => Json(Array.Empty<object>())
            };
        });
        await using var context = Setup(handler);
        AssetDto? created = null;
        var card = await SubmitManually(context, saved => created = saved);
        card.WaitForAssertion(() => Assert.Contains(card.FindAll("button"), button => button.TextContent.Trim() == "Check again"));

        isStored = true;
        await Button(card, "Check again").ClickAsync(new());

        card.WaitForAssertion(() => Assert.Equal(2, created?.Id));
        Assert.Equal(1, creations);
    }

    [Fact]
    public async Task FailedCurrencyListIsToldAtTheFieldsUntilItLoads()
    {
        var fails = true;
        using var handler = new Handler((request, _) => Task.FromResult(!request.RequestUri!.AbsolutePath.EndsWith("/GetAll") ? Json(Array.Empty<object>())
            : fails ? new(HttpStatusCode.InternalServerError) : Json(new[] { new { Id = 2, ShortName = "EUR", Symbol = "€" } })));
        await using var context = Setup(handler);
        var card = context.Render<AssetAddCard>(p => p.Add(x => x.Catalog, Array.Empty<AssetDto>()));
        await Button(card, "Enter manually").ClickAsync(new());

        Assert.Contains("Couldn’t load the currency list.", card.Find("[role=alert]").TextContent);
        Assert.Null(context.Services.GetRequiredService<StatusMessages>().Current);

        fails = false;
        await Button(card, "Try again").ClickAsync(new());

        Assert.Empty(card.FindAll("[role=alert]"));
        Assert.NotEmpty(card.FindAll("option[value=EUR]"));
    }

    [Fact]
    public async Task TickingARemovedListingAgainDropsTheUndoLine()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(Array.Empty<object>())));
        await using var context = Setup(handler);
        var card = context.Render<AssetAddCard>(p => p.Add(x => x.Catalog, Array.Empty<AssetDto>()));
        Button(card, "Enter manually").Click();
        Button(card, "Add listing").Click();
        card.FindAll("button").First(x => x.TextContent.Trim() == "Remove listing").Click();
        Assert.Equal("Undo", context.Services.GetRequiredService<StatusMessages>().Current?.ActionName);

        card.FindAll(".asset-add-review-row input")[0].Change(true);

        Assert.Null(context.Services.GetRequiredService<StatusMessages>().Current);
    }

    private static async Task<IRenderedComponent<AssetAddCard>> SubmitManually(BunitContext context, Action<AssetDto>? created = null)
    {
        var card = context.Render<AssetAddCard>(p => p.Add(x => x.Catalog, Array.Empty<AssetDto>())
            .Add(x => x.OnCreated, (AssetDto saved) => created?.Invoke(saved)));
        await Button(card, "Enter manually").ClickAsync(new());
        await Button(card, "Create asset").ClickAsync(new());
        foreach (var value in new[] { "Lunafold Orchard", "LUNA", "XQVA", "Quill Exchange" })
            card.Find("input[aria-invalid=true]").Input(value);
        card.Find(".asset-add-listing-fields select").Change("GBX");
        await Button(card, "Create asset").ClickAsync(new());
        return card;
    }

    private static BunitContext Setup(HttpMessageHandler handler)
    {
        var context = new BunitContext();
        context.AddStatusMessages();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var http = new HttpClient(handler) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new AssetHttpClient(http, NullLogger<AssetHttpClient>.Instance));
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        return context;
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<AssetAddCard> card, string name) =>
        card.FindAll("button").Single(button => button.TextContent.Trim() == name);

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
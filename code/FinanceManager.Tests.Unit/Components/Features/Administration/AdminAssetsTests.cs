using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.Components.Assets;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration;

[Trait("Category", "Unit")]
public sealed class AdminAssetsTests : IAsyncDisposable
{
    private static readonly AssetDto[] _assets =
    [
        new() { Id = 1, Name = "Inkfen Water", Type = AssetType.Stock, Isin = "ZZ9400000010" },
        new() { Id = 2, Name = "Lunafold Orchard", Type = AssetType.ETF, Isin = "ZZ9400000042" }
    ];

    private readonly BunitContext _context = new();
    private readonly Mock<IDialogService> _dialogs = new();
    private bool _catalogFails;
    private bool _queueFails;
    private bool _assetFails;
    // The asset with id 1 or 3 when it is not one of the invented ones above.
    private AssetDto? _stored;
    private bool _isDeleted;
    private AssetDto[] _catalog = _assets;
    // The catalog is held back only once an asset was created.
    private TaskCompletionSource? _pendingCatalog;
    private TaskCompletionSource? _pendingWrite;
    private TaskCompletionSource<HttpResponseMessage>? _pendingAsset;

    [Fact]
    public void TitleIsInTheAppBar()
    {
        Open("Inkfen Water");

        var appBar = _context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-title"));

        Assert.Equal("Assets", appBar.Find("h1").TextContent);
    }

    [Fact]
    public async Task EscapeClosesAnUntouchedCardWithoutAsking()
    {
        var page = Open("Inkfen Water");

        await page.Find(".asset-directory").KeyDownAsync(Key.Escape);

        Assert.Empty(page.FindAll(".asset-panel"));
        _dialogs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task List_IsCentered_UntilTheCardFirstOpens()
    {
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        Assert.Contains("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await page.FindAll(".asset-row")[0].ClickAsync(new());
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await page.Find(".asset-close").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".asset-panel")));
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);
    }

    [Theory]
    [InlineData(null, "Inkfen Water")]
    [InlineData(true, "Lunafold Orchard")]
    public async Task SwitchingRowsWithEditsAsksFirst(bool? answer, string expected)
    {
        SetAnswer(answer);
        var page = Open("Inkfen Water");
        Button(page, "Edit details").Click();
        page.Find(".asset-panel input[required]").Input("Inkfen Revised");

        await page.FindAll(".asset-row")[1].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains(expected, page.Find(".asset-row[aria-current=true]").TextContent));
        Assert.Equal(answer is null, page.FindAll(".asset-panel input[required]").Any(x => x.GetAttribute("value") == "Inkfen Revised"));
    }

    [Fact]
    public async Task ClosingWithEditsKeepsTheCardWhenNotConfirmed()
    {
        SetAnswer(null);
        var page = Open("Inkfen Water");
        Button(page, "Edit details").Click();
        page.Find(".asset-panel input[required]").Input("Inkfen Revised");

        await page.Find(".asset-close").ClickAsync(new());

        Assert.Equal("Inkfen Revised", page.Find(".asset-panel input[required]").GetAttribute("value"));
    }

    [Fact]
    public async Task LateAnswerForAnEarlierRowDoesNotReplaceTheCreatedAsset()
    {
        _pendingAsset = new();
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        page.FindAll(".asset-row")[0].Click();
        await Button(page, "＋ Add asset").ClickAsync(new());
        var card = page.FindComponent<AssetAddCard>();
        await page.InvokeAsync(() => card.Instance.OnCreated.InvokeAsync(_assets[1]));

        await page.InvokeAsync(() => _pendingAsset.SetResult(Json(_assets[0])));

        page.WaitForAssertion(() => Assert.Equal("Lunafold Orchard", page.Find(".asset-inspector h2").TextContent));
    }

    [Fact]
    public async Task FailedCatalogCanBeRetriedWhereItWouldBe()
    {
        _catalogFails = true;

        var page = Render();

        var messages = _context.Services.GetRequiredService<StatusMessages>();
        page.WaitForAssertion(() => Assert.Contains("Couldn’t load assets.", page.Find("[role=alert]").TextContent));
        Assert.DoesNotContain("No assets yet.", page.Markup);
        _catalogFails = false;
        await Button(page, "Try again").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("Inkfen Water", page.Markup));
        Assert.Null(messages.Current);
    }

    [Fact]
    public async Task FailedAttentionQueueIsNotShownAsAllDone()
    {
        _queueFails = true;
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        Assert.Empty(page.FindAll("[role=alert]"));

        await page.FindAll(".asset-filters button")[1].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("Couldn’t load the assets that need attention.", page.Find("[role=alert]").TextContent));
        Assert.Empty(page.FindAll(".asset-row"));
        _queueFails = false;
        await Button(page, "Try again").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("Nothing needs attention.", page.Markup));
    }

    [Fact]
    public async Task FailedAssetCanBeRetriedInItsPanel()
    {
        _assetFails = true;
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        await page.FindAll(".asset-row")[0].ClickAsync(new());
        page.WaitForAssertion(() => Assert.Equal("Couldn’t load the asset.", page.Find(".asset-panel [role=alert]").TextContent));

        _assetFails = false;
        await Button(page, "Try again").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Equal("Inkfen Water", page.Find(".asset-inspector h2").TextContent));
    }

    [Fact]
    public async Task DeletedAssetIsNotAnExistingOneForANewAsset()
    {
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        await page.InvokeAsync(() => _context.Services.GetRequiredService<StatusMessages>()
            .Delete(("admin-asset", 1L), "Inkfen Water", () => Task.FromResult<string?>(null)));

        await Button(page, "＋ Add asset").ClickAsync(new());

        Assert.Equal([2L], page.FindComponent<AssetAddCard>().Instance.Catalog.Select(asset => asset.Id));
    }

    [Fact]
    public async Task AnotherAssetOpensAfterOneWasCreated()
    {
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        await CreateAssetAsync(page);
        page.WaitForAssertion(() => Assert.Equal("Reed Lantern", page.Find(".asset-inspector h2").TextContent));

        Assert.False(page.Find(".asset-close").HasAttribute("disabled"));
        await page.FindAll(".asset-row").First(row => row.TextContent.Contains("Lunafold")).ClickAsync(new());

        page.WaitForAssertion(() => Assert.Equal("Lunafold Orchard", page.Find(".asset-inspector h2").TextContent));
    }

    [Fact]
    public async Task SavingTheCreatedAssetKeepsThePageLockedWhenTheCatalogArrives()
    {
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        _pendingCatalog = new();
        var creating = CreateAssetAsync(page);
        page.WaitForAssertion(() => Assert.Equal("Reed Lantern", page.Find(".asset-inspector h2").TextContent));
        Assert.False(page.Find(".asset-close").HasAttribute("disabled"));

        _pendingWrite = new();
        await Button(page, "Edit details").ClickAsync(new());
        page.Find(".asset-panel input[required]").Input("Reed Lamp");
        var saving = Button(page, "Save").ClickAsync(new());
        page.WaitForAssertion(() => Assert.True(page.Find(".asset-close").HasAttribute("disabled")));

        _pendingCatalog.SetResult();
        await creating;
        page.Render();
        Assert.True(page.Find(".asset-close").HasAttribute("disabled"));

        _pendingWrite.SetResult();
        await saving;
        page.WaitForAssertion(() => Assert.False(page.Find(".asset-close").HasAttribute("disabled")));
    }

    [Fact]
    public async Task AnotherAssetOpensAfterOneWasDeletedWithTheQuestion()
    {
        SetAnswer(true);
        _stored = new() { Id = 1, Name = "Inkfen Water", Listings = [new() { Id = 11, AssetId = 1, Ticker = "INK", ExchangeMic = "XINK", TradingCurrency = "EUR" }] };
        var page = Open("Inkfen Water");
        await Button(page, "Delete asset").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".asset-panel")));

        await page.FindAll(".asset-row").First(row => row.TextContent.Contains("Lunafold")).ClickAsync(new());

        page.WaitForAssertion(() => Assert.Equal("Lunafold Orchard", page.Find(".asset-inspector h2").TextContent));
    }

    [Fact]
    public async Task LeavingBeforeAnAssetLoadFailsDoesNotOfferARetry()
    {
        _pendingAsset = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        var pendingClick = page.FindAll(".asset-row")[0].ClickAsync(new());
        page.WaitForElement("[aria-label='Loading asset']");

        await _context.DisposeComponentsAsync();
        _pendingAsset.SetResult(new(HttpStatusCode.ServiceUnavailable));
        await pendingClick;

        Assert.Null(_context.Services.GetRequiredService<StatusMessages>().Current);
    }

    [Fact]
    public async Task ListingAddedWhileTheDeleteIsHeldKeepsTheAssetAndIsShown()
    {
        _stored = new() { Id = 1, Name = "Inkfen Water" };
        var page = Open("Inkfen Water");
        await Button(page, "Delete asset").ClickAsync(new());
        _stored.Listings = [new() { Id = 11, AssetId = 1, Ticker = "INK", ExchangeMic = "XINK", TradingCurrency = "EUR" }];

        var messages = _context.Services.GetRequiredService<StatusMessages>();
        await page.InvokeAsync(() => messages.SendDeletesAsync());

        Assert.False(_isDeleted);
        Assert.Equal("Inkfen Water was not deleted. It has listings now. To delete them too, use Delete asset on its card.", messages.Current?.Text);
        page.WaitForAssertion(() => Assert.Contains("INK", page.Find(".asset-inspector").TextContent));

        // Now it asks.
        SetAnswer(true);
        await Button(page, "Delete asset").ClickAsync(new());
        page.WaitForAssertion(() => Assert.True(_isDeleted));
        _dialogs.Verify(x => x.ShowMessageBoxAsync("Delete asset?", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DialogOptions>()));
    }

    [Fact]
    public async Task DeletingTheOnlyAssetOfTheLastPageShowsThePageBeforeIt()
    {
        _catalog = [.. Enumerable.Range(1, 21).Select(id => new AssetDto { Id = id, Name = $"Asset {id:00}" })];
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(20, page.FindAll(".asset-row").Count));
        await page.InvokeAsync(() => page.FindComponent<MudPagination>().Instance.SelectedChanged.InvokeAsync(2));
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".asset-row")));

        await page.InvokeAsync(() => _context.Services.GetRequiredService<StatusMessages>()
            .Delete(("admin-asset", 21L), "Asset 21", () => Task.FromResult<string?>(null)));

        page.WaitForAssertion(() => Assert.Equal(20, page.FindAll(".asset-row").Count));
    }

    private void SetAnswer(bool? answer) => _dialogs.Setup(x => x.ShowMessageBoxAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DialogOptions>())).ReturnsAsync(answer);

    private IRenderedComponent<AdminAssets> Open(string name)
    {
        var page = Render();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".asset-row").Count));
        page.FindAll(".asset-row").Single(x => x.TextContent.Contains(name)).Click();
        page.WaitForElement(".asset-inspector");
        return page;
    }

    private static async Task CreateAssetAsync(IRenderedComponent<AdminAssets> page)
    {
        await Button(page, "＋ Add asset").ClickAsync(new());
        await Button(page, "Enter manually").ClickAsync(new());
        await Button(page, "Create asset").ClickAsync(new());
        foreach (var value in new[] { "Reed Lantern", "REED", "XQVA", "Quill Exchange" })
            page.Find("input[aria-invalid=true]").Input(value);
        page.Find(".asset-add-listing-fields select").Change("GBX");
        await Button(page, "Create asset").ClickAsync(new());
    }

    private IRenderedComponent<AdminAssets> Render()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = _context.JSInterop.SetupModule("./_content/FinanceManager.Components/Features/Administration/Components/AdminAssets.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        module.SetupModule("attach", _ => true).Mode = JSRuntimeMode.Loose;
        _context.Services.AddMudServices();
        _context.Services.AddSingleton(_dialogs.Object);
        var http = new HttpClient(new Handler(request => _pendingAsset is not null && request.RequestUri!.AbsolutePath == "/api/admin/assets/1"
            ? _pendingAsset.Task : AnswerAsync(request)))
        { BaseAddress = new("http://localhost/") };
        _context.Services.AddSingleton(new AssetHttpClient(http, NullLogger<AssetHttpClient>.Instance));
        _context.Services.AddSingleton(new CurrencyHttpClient(http));
        _context.AddStatusMessages();
        return _context.Render<AdminAssets>();
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        // Like a real answer, so the page is drawn, and the card gone, before the card has finished.
        if (request.Method != HttpMethod.Get) await Task.Delay(1);
        if (request.Method == HttpMethod.Delete)
        {
            // Like the API: an asset that was thought to be empty is not deleted with the listings it got since.
            if (request.RequestUri.Query == "?onlyEmpty=true" && _stored?.Listings.Count > 0)
                return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { reason = "listings" }) };
            _isDeleted = true;
            return new(HttpStatusCode.NoContent);
        }

        if (path.EndsWith("/create"))
        {
            _stored = (await request.Content!.ReadFromJsonAsync<AssetDto>())!;
            _stored.Id = 3;
            return Json(_stored);
        }

        if (request.Method == HttpMethod.Put && _pendingWrite is not null) await _pendingWrite.Task;
        if (_stored is not null && path == "/api/admin/assets" && _pendingCatalog is not null) await _pendingCatalog.Task;
        if (_stored is null || path != $"/api/admin/assets/{_stored.Id}") return Answer(request);
        return _isDeleted ? new(HttpStatusCode.NotFound) : Json(_stored);
    }

    private HttpResponseMessage Answer(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/api/Currency/GetAll" => Json(Array.Empty<object>()),
        "/api/admin/assets/incomplete" => _queueFails ? new(HttpStatusCode.InternalServerError) : Json(new IncompleteAssetPage([], 0, 1, 20)),
        "/api/admin/assets" => _catalogFails ? new(HttpStatusCode.InternalServerError) : Json(_catalog),
        "/api/admin/assets/1" => _assetFails ? new(HttpStatusCode.InternalServerError) : Json(_assets[0]),
        "/api/admin/assets/2" => Json(_assets[1]),
        _ => new(HttpStatusCode.NotFound)
    };

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<AdminAssets> page, string name) =>
        page.FindAll("button").Single(button => button.TextContent.Trim() == name);

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}
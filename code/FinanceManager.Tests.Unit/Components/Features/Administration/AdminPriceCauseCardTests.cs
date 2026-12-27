using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Administration;

[Trait("Category", "Unit")]
public sealed class AdminPriceCauseCardTests : IAsyncDisposable
{
    private readonly BunitContext _context = new();
    private static readonly DateOnly _day = new(2026, 9, 3);

    public AdminPriceCauseCardTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddMudServices();
    }

    [Fact]
    public async Task SourceCauseShowsTheConfiguredDailyLimitAndStartsOneRunForTheGroup()
    {
        AdminMissingPriceFetchRequest? started = null;
        var group = new MissingPriceGroup(MissingPriceCause.SourceGaveNoPrice, MarketDataProvider.AlphaVantage, null,
        [
            new MissingPriceDay(1, _day, null),
            new MissingPriceDay(1, _day.AddDays(1), null)
        ]);
        var page = _context.Render<AdminPriceCauseCard>(parameters => parameters
            .Add(component => component.Group, group)
            .Add(component => component.Month, new DateOnly(2026, 9, 1))
            .Add(component => component.Listings, new Dictionary<long, MissingPriceListing>
            {
                [1] = Listing(1, MarketDataProvider.AlphaVantage)
            })
            .Add(component => component.Providers,
            [new MissingPriceProviderMetadata(MarketDataProvider.AlphaVantage, 25, "requests", true, true)])
            .Add(component => component.OnFetch, EventCallback.Factory.Create<AdminMissingPriceFetchRequest>(this, request => started = request)));

        Assert.Contains("25 requests/day", page.Markup);
        await page.FindAll("button").Single(button => button.TextContent.Contains("Fetch missing prices", StringComparison.Ordinal)).ClickAsync(new());

        Assert.NotNull(started);
        Assert.Equal(MarketDataProvider.AlphaVantage, started.Provider);
        Assert.Equal(new DateOnly(2026, 9, 1), started.Month);
        Assert.Equal(new long[] { 1 }, started.ListingIds);
    }

    [Fact]
    public async Task ExchangeCauseOffersReversibleClosureForOnlyTheGroupedDays()
    {
        IReadOnlyList<ExchangePriceClosure>? saved = null;
        var group = new MissingPriceGroup(MissingPriceCause.ExchangeWithoutPrices, null, "XTEST",
        [
            new MissingPriceDay(1, _day, null),
            new MissingPriceDay(2, _day, null)
        ]);
        var page = _context.Render<AdminPriceCauseCard>(parameters => parameters
            .Add(component => component.Group, group)
            .Add(component => component.Listings, new Dictionary<long, MissingPriceListing>
            {
                [1] = Listing(1, MarketDataProvider.AlphaVantage),
                [2] = Listing(2, MarketDataProvider.AlphaVantage)
            })
            .Add(component => component.Providers, Array.Empty<MissingPriceProviderMetadata>())
            .Add(component => component.OnMarkClosed, EventCallback.Factory.Create<IReadOnlyList<ExchangePriceClosure>>(this, closures => saved = closures)));

        await page.FindAll("button").Single(button => button.TextContent.Contains("Mark these exchange days closed", StringComparison.Ordinal)).ClickAsync(new());

        Assert.Equal(new[] { new ExchangePriceClosure("XTEST", _day) }, saved);
        Assert.Contains("reversible", page.Markup);
    }

    private static MissingPriceListing Listing(long id, MarketDataProvider provider) =>
        new(id, $"Asset {id}", $"T{id}", "XTEST", "Test Exchange", "USD", [provider]);

    public ValueTask DisposeAsync() => _context.DisposeAsync();
}
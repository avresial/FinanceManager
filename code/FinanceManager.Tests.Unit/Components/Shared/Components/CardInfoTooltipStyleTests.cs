using AngleSharp;
using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Shared.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using MudBlazor.Services;
using System.Text.Json;
using TestContext = Xunit.TestContext;

namespace FinanceManager.Tests.Unit.Components.Shared.Components;

/// <summary>
/// Resolves the rendered tooltip against the real MudBlazor stylesheet. MudBlazor's own tooltip rule once
/// outranked the card tooltip and painted its text on dark grey.
/// </summary>
[Trait("Category", "Unit")]
public class CardInfoTooltipStyleTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("fm-card-info-glossary")]
    public async Task TooltipColours_WinOverMudBlazorDefaults(string? tooltipClass)
    {
        var tooltipMarkup = await RenderOpenTooltip(tooltipClass);
        var mudBlazorCss = await ReadAsset("MudBlazor.min.css");
        var tooltipCss = await ReadAsset(Path.Combine("css", "card-info-affordance.css"));

        // MudBlazor comes last, so the card tooltip must win by specificity and not by load order.
        using var browsingContext = BrowsingContext.New(Configuration.Default.WithCss());
        using var document = await browsingContext.OpenAsync(
            response => response.Content($"<style>{tooltipCss}</style><style>{mudBlazorCss}</style>{tooltipMarkup}"),
            TestContext.Current.CancellationToken);
        var tooltip = document.QuerySelector(".fm-card-info-tooltip");
        Assert.NotNull(tooltip);

        var styles = document.DefaultView!.GetStyleCollection(new DefaultRenderDevice { DeviceWidth = 1280, FontSize = 16 });
        var surface = styles.ComputeCascadedStyle(tooltip, null!);
        var arrow = styles.ComputeCascadedStyle(tooltip.Pseudo("after")!, null!);

        Assert.Equal("var(--mud-palette-surface)", surface.GetPropertyValue("background-color"));
        Assert.Equal("var(--mud-palette-text-primary)", surface.GetPropertyValue("color"));
        Assert.Equal("var(--mud-palette-surface)", arrow.GetPropertyValue("border-top-color"));
    }

    private static async Task<string> RenderOpenTooltip(string? tooltipClass)
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var provider = context.Render<MudPopoverProvider>();
        var cut = context.Render<CardInfoTooltip>(parameters => parameters
            .Add(p => p.Text, "What this card shows")
            .Add(p => p.TooltipClass, tooltipClass));

        await cut.Find("div.mud-tooltip-root").TriggerEventAsync("onpointerenter", new PointerEventArgs());
        provider.WaitForElement(".fm-card-info-tooltip");
        return provider.Markup;
    }

    // The build lists the folders of all static web assets, including those of NuGet packages.
    private static async Task<string> ReadAsset(string relativePath)
    {
        await using var manifest = File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "FinanceManager.Components.staticwebassets.runtime.json"));
        using var json = await JsonDocument.ParseAsync(manifest, cancellationToken: TestContext.Current.CancellationToken);
        var path = json.RootElement.GetProperty("ContentRoots").EnumerateArray()
            .Select(root => Path.Combine(root.GetString()!, relativePath))
            .First(File.Exists);
        return await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
    }
}
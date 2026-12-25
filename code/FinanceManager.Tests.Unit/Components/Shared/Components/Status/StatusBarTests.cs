using Bunit;
using FinanceManager.Components.Shared.Components.Status;
using FinanceManager.Components.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace FinanceManager.Tests.Unit.Components.Shared.Components.Status;

[Trait("Category", "Unit")]
public sealed class StatusBarTests : IAsyncDisposable
{
    private readonly BunitContext _context = new();
    private readonly ManualTimeProvider _clock = new();
    private readonly StatusMessages _messages;
    private int _sent;

    public StatusBarTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddSingleton<TimeProvider>(_clock);
        _context.Services.AddScoped<StatusMessages>();
        _messages = _context.Services.GetRequiredService<StatusMessages>();
    }

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    private void Delete() => _messages.Delete("rent", "Rent", () =>
    {
        _sent++;
        return Task.FromResult<string?>(null);
    });

    [Fact]
    public void Undo_IsAnnouncedPolitely_WithItsRingAndShortcut()
    {
        var cut = _context.Render<StatusBar>();
        Assert.Empty(cut.Find("[role=status]").Children);
        Assert.Empty(cut.Find("[role=alert]").Children);

        Delete();

        cut.WaitForAssertion(() => Assert.Contains("Rent deleted.", cut.Find("[role=status]").TextContent));
        Assert.Contains("animation-duration:7000ms;animation-delay:-0ms", cut.Find(".fm-status-ring-left").GetAttribute("style"));
        var undo = cut.Find("[data-status-undo]");
        Assert.Equal("Control+Z Meta+Z", undo.GetAttribute("aria-keyshortcuts"));
        undo.Click();
        cut.WaitForAssertion(() => Assert.Contains("Rent is back.", cut.Markup));
    }

    [Fact]
    public void Problem_InterruptsAndStays_UntilItIsClosed()
    {
        var cut = _context.Render<StatusBar>();
        _messages.ShowError("Not saved.", () => Task.CompletedTask);

        cut.WaitForAssertion(() => Assert.Contains("Not saved.", cut.Find("[role=alert]").TextContent));
        Assert.Empty(cut.FindAll("[data-status-undo], .fm-status-ring"));
        _clock.Advance(60_000);
        cut.Find("[aria-label='Close message']").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.Find("[role=alert]").Children));
    }

    [Fact]
    public async Task PointerAndFocus_HoldTheMessage_UntilBothAreGone()
    {
        var cut = _context.Render<StatusBar>();
        Delete();
        var message = cut.WaitForElement(".fm-status-message");

        await message.TriggerEventAsync("onpointerenter", new PointerEventArgs());
        await message.TriggerEventAsync("onfocusin", new FocusEventArgs());
        await message.TriggerEventAsync("onpointerleave", new PointerEventArgs());
        _clock.Advance(60_000);
        Assert.Equal(0, _sent);

        await message.TriggerEventAsync("onfocusout", new FocusEventArgs());
        _clock.Advance(7000);
        Assert.Equal(1, _sent);
    }

    [Fact]
    public void AnotherLayout_ContinuesTheRing()
    {
        Delete();
        _clock.Advance(3000);

        Assert.Contains("animation-delay:-3000ms", _context.Render<StatusBar>().Find(".fm-status-ring-left").GetAttribute("style"));
    }

    [Fact]
    public void OnlyAnotherPage_EndsWhatThisOneOffered()
    {
        var navigation = _context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("Admin/Bonds");
        _context.Render<StatusBar>();
        _messages.Show("Rate removed.", () => Task.CompletedTask);

        navigation.NavigateTo("Admin/Bonds?bond=7");
        Assert.NotNull(_messages.Current);
        navigation.NavigateTo("Admin/Users");
        Assert.Null(_messages.Current);
    }
}
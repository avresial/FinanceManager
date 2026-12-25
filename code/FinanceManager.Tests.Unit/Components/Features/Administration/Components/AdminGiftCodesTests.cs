using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.GiftCodes;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class AdminGiftCodesTests
{
    private readonly ManualTimeProvider _clock = new();

    [Fact]
    public async Task Revoke_ShowsTheCodeAsRevokedAtOnce_AndIsSentWhenUndoIsOver()
    {
        using var handler = new Handler(HttpStatusCode.NoContent);
        await using var context = Context(handler, out var messages);
        var page = await RevokeAsync(context);

        Assert.Equal("Gift code ending in QX7Z revoked.", messages.Current?.Text);
        Assert.Equal(GiftCodeState.Revoked.ToString(), page.Find(".mud-chip").TextContent.Trim());
        Assert.Equal(0, handler.Revokes);

        _clock.Advance(StatusMessagesSetup.UndoTime);

        page.WaitForAssertion(() => Assert.Equal(2, handler.Loads));
        Assert.Equal(1, handler.Revokes);
    }

    [Fact]
    public async Task Revoke_Undone_LeavesTheCodeActive()
    {
        using var handler = new Handler(HttpStatusCode.NoContent);
        await using var context = Context(handler, out var messages);
        var page = await RevokeAsync(context);

        await page.InvokeAsync(messages.PressAsync);
        _clock.Advance(StatusMessagesSetup.UndoTime);

        page.WaitForAssertion(() => Assert.Single(RevokeButtons(page)));
        Assert.Equal(0, handler.Revokes);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "It is no longer active.", 2)]
    [InlineData(HttpStatusCode.InternalServerError, "The server could not do it.", 1)]
    public async Task Revoke_Failed_SaysWhy_AndReloadsWhenTheListIsOld(HttpStatusCode status, string reason, int loads)
    {
        using var handler = new Handler(status);
        await using var context = Context(handler, out var messages);
        var page = await RevokeAsync(context);

        _clock.Advance(StatusMessagesSetup.UndoTime);

        page.WaitForAssertion(() => Assert.Equal($"Gift code ending in QX7Z was not revoked. {reason}", messages.Current?.Text));
        page.WaitForAssertion(() => Assert.Single(RevokeButtons(page)));
        Assert.Equal(loads, handler.Loads);
    }

    [Fact]
    public async Task ALoadThatFailsAfterThePageIsLeft_IsNotTold()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        using var handler = new Handler(HttpStatusCode.NoContent) { LoadAnswer = answer.Task };
        await using var context = Context(handler, out var messages);
        context.Render<AdminGiftCodes>();

        await context.DisposeComponentsAsync();
        answer.SetResult(new(HttpStatusCode.InternalServerError));

        Assert.Null(messages.Current);
    }

    private static List<AngleSharp.Dom.IElement> RevokeButtons(IRenderedComponent<AdminGiftCodes> page) =>
        [.. page.FindAll("button").Where(button => button.TextContent.Trim() == "Revoke")];

    private static async Task<IRenderedComponent<AdminGiftCodes>> RevokeAsync(BunitContext context)
    {
        context.Render<MudPopoverProvider>();
        var page = context.Render<AdminGiftCodes>();
        page.WaitForAssertion(() => Assert.Single(RevokeButtons(page)));
        await RevokeButtons(page)[0].ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => Assert.Empty(RevokeButtons(page)));
        return page;
    }

    private BunitContext Context(HttpMessageHandler handler, out StatusMessages messages)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        messages = context.AddStatusMessages(_clock);
        context.Services.AddSingleton(new GiftCodeHttpClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        return context;
    }

    private sealed class Handler(HttpStatusCode revokeStatus) : HttpMessageHandler
    {
        public int Loads { get; private set; }
        public int Revokes { get; private set; }
        public Task<HttpResponseMessage>? LoadAnswer { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get)
            {
                Revokes++;
                return Task.FromResult(new HttpResponseMessage(revokeStatus));
            }

            Loads++;
            if (LoadAnswer is not null) return LoadAnswer;
            GiftCodeDto[] codes = [new(3, "QX7Z", PricingLevel.Basic, null, GiftCodeState.Active, new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), 1, null, null, null, null)];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(codes) });
        }
    }
}
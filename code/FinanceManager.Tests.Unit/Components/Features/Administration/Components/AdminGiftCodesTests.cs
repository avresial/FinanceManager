using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.GiftCodes;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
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
        Assert.Equal("Revoked", page.Find(".gift-item .gift-what").TextContent.Trim());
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

    [Fact]
    public async Task Create_ShowsTheCodeOnceAndMarksTheRow_DoneClearsBoth()
    {
        using var handler = new Handler(HttpStatusCode.NoContent);
        await using var context = Context(handler, out var messages);
        var page = context.Render<AdminGiftCodes>();

        await page.Find("input[value='Premium']").ChangeAsync("Premium");
        await page.Find("input[type=text]").InputAsync("  Winter giveaway  ");
        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() =>
        {
            Assert.Equal(new GenerateGiftCode(PricingLevel.Premium, "Winter giveaway"), handler.LastRequest);
            Assert.Equal(Handler.FullCode, page.Find(".gift-once code").TextContent);
            Assert.Equal(1, page.Markup.Split(Handler.FullCode, StringSplitOptions.None).Length - 1);
            Assert.Contains("Winter giveaway", page.Find(".gift-item.gift-fresh").TextContent);
            Assert.Null(messages.Current);
        });

        await PressAsync(page, "Done");
        page.WaitForAssertion(() =>
        {
            Assert.DoesNotContain(Handler.FullCode, page.Markup);
            Assert.Empty(page.FindAll(".gift-fresh"));
            Assert.Single(page.FindAll("input[placeholder='Optional']"));
        });
    }

    [Fact]
    public async Task Create_TwoSubmitsWhileWaiting_SendOneRequest()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        using var handler = new Handler(HttpStatusCode.NoContent) { CreateAnswer = answer.Task };
        await using var context = Context(handler, out _);
        var page = context.Render<AdminGiftCodes>();

        var firstSubmit = page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Contains("Creating…", page.Find("button[type=submit]").TextContent));
        await page.Find("form").SubmitAsync();
        Assert.Equal(1, handler.Creates);

        answer.SetResult(handler.GeneratedResponse());
        await firstSubmit;
        page.WaitForAssertion(() => Assert.Equal(Handler.FullCode, page.Find(".gift-once code").TextContent));
    }

    [Fact]
    public async Task Create_AnAnswerAfterLeavingDoesNotReloadOrShowAMessage()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        using var handler = new Handler(HttpStatusCode.NoContent) { CreateAnswer = answer.Task };
        await using var context = Context(handler, out var messages);
        var page = context.Render<AdminGiftCodes>();

        var submit = page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Equal(1, handler.Creates));
        await context.DisposeComponentsAsync();
        answer.SetResult(handler.GeneratedResponse());
        await submit;

        Assert.Equal(1, handler.Loads);
        Assert.Null(messages.Current);
    }

    [Fact]
    public async Task Copy_ShowsFeedbackAndCanBeCancelledByDone()
    {
        using var handler = new Handler(HttpStatusCode.NoContent);
        await using var context = Context(handler, out _);
        var page = context.Render<AdminGiftCodes>();
        await page.Find("form").SubmitAsync();

        var copy = PressAsync(page, "Copy");
        page.WaitForAssertion(() => Assert.Contains("Copied", page.Find(".gift-once .gift-primary").TextContent));
        var invocation = Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]);
        Assert.Equal(Handler.FullCode, Assert.Single(invocation.Arguments));

        await PressAsync(page, "Done");
        await copy;
        page.WaitForAssertion(() => Assert.DoesNotContain(Handler.FullCode, page.Markup));
    }

    [Fact]
    public async Task Create_FailureKeepsTheTypedNote()
    {
        using var handler = new Handler(HttpStatusCode.NoContent)
        {
            CreateAnswer = Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
        };
        await using var context = Context(handler, out var messages);
        var page = context.Render<AdminGiftCodes>();

        await page.Find("input[type=text]").InputAsync("Draft note");
        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() =>
        {
            Assert.Equal("Draft note", page.Find("input[type=text]").GetAttribute("value"));
            Assert.Equal("Couldn't create the gift code. Please try again.", messages.Current?.Text);
        });
    }

    [Fact]
    public async Task Revoke_NewCodeIsHiddenWhileRevokedAndRestoredOnUndo()
    {
        using var handler = new Handler(HttpStatusCode.NoContent);
        await using var context = Context(handler, out var messages);
        var page = context.Render<AdminGiftCodes>();
        await page.Find("form").SubmitAsync();

        var revoke = page.Find(".gift-fresh button[aria-label^='Revoke ']");
        await revoke.ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() =>
        {
            Assert.DoesNotContain(Handler.FullCode, page.Markup);
            Assert.Empty(page.FindAll(".gift-once button"));
        });

        await page.InvokeAsync(messages.PressAsync);
        page.WaitForAssertion(() => Assert.Equal(Handler.FullCode, page.Find(".gift-once code").TextContent));
    }

    [Fact]
    public async Task List_ShowsEachStateAndOmitsMissingUsers()
    {
        var date = new DateTime(2024, 12, 23, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
        using var handler = new Handler(HttpStatusCode.NoContent)
        {
            Codes =
            [
                Handler.Example,
                Handler.Example with { Id = 4, State = GiftCodeState.Redeemed, RedeemedAtUtc = date, RedeemedByUserId = 165 },
                Handler.Example with { Id = 5, State = GiftCodeState.Revoked, RevokedAtUtc = date, RevokedByUserId = 2 },
                Handler.Example with { Id = 6, State = GiftCodeState.Redeemed, RedeemedAtUtc = date }
            ]
        };
        await using var context = Context(handler, out _);
        var page = context.Render<AdminGiftCodes>();

        page.WaitForAssertion(() =>
        {
            Assert.Collection(page.FindAll(".gift-item .gift-what"),
                item => Assert.Equal("Unused", item.TextContent),
                item => Assert.Equal("Used 23 Dec 2024 · user 165", item.TextContent),
                item => Assert.Equal("Revoked 23 Dec 2024 · user 2", item.TextContent),
                item => Assert.Equal("Used 23 Dec 2024", item.TextContent));
            Assert.Equal("No note", page.Find(".gift-item .gift-for").TextContent);
            Assert.Contains(" · user 1", page.Find(".gift-item .gift-created").GetAttribute("title"));
        });
    }

    [Fact]
    public async Task FirstLoad_ShowsSkeletonThenInlineErrorWithRetry()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        using var handler = new Handler(HttpStatusCode.NoContent) { LoadAnswer = answer.Task };
        await using var context = Context(handler, out var messages);
        var page = context.Render<AdminGiftCodes>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".gift-skeleton")));

        handler.LoadAnswer = null;
        answer.SetResult(new(HttpStatusCode.InternalServerError));
        page.WaitForAssertion(() =>
        {
            Assert.Contains("Couldn't load the gift codes", page.Markup);
            Assert.Contains("Check the connection and try again.", page.Markup);
            Assert.Null(messages.Current);
        });

        await PressAsync(page, "Try again");
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".gift-item")));
    }

    [Fact]
    public async Task Refresh_KeepsRowsDuringLoadAndReportsFailureOnce()
    {
        using var handler = new Handler(HttpStatusCode.NoContent);
        await using var context = Context(handler, out var messages);
        var page = context.Render<AdminGiftCodes>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".gift-item")));

        var answer = new TaskCompletionSource<HttpResponseMessage>();
        handler.LoadAnswer = answer.Task;
        var refresh = page.Find("button[aria-label='Refresh']").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() =>
        {
            Assert.Single(page.FindAll(".gift-item"));
            Assert.Empty(page.FindAll(".gift-skeleton"));
            Assert.NotNull(page.Find("button[aria-label='Refresh']").GetAttribute("disabled"));
        });

        handler.LoadAnswer = null;
        answer.SetResult(new(HttpStatusCode.InternalServerError));
        await refresh;
        page.WaitForAssertion(() =>
        {
            Assert.Single(page.FindAll(".gift-item"));
            Assert.DoesNotContain("Couldn't load", page.Markup);
            Assert.Equal("Couldn't load the gift codes.", messages.Current?.Text);
        });
        await page.InvokeAsync(messages.PressAsync);
        page.WaitForAssertion(() => Assert.Null(messages.Current));
    }

    [Fact]
    public async Task FailedPageTurn_KeepsCurrentRowsAndPageNumberUntilRetrySucceeds()
    {
        using var handler = new Handler(HttpStatusCode.NoContent)
        {
            Codes = [.. Enumerable.Range(1, 51).Select(id => Handler.Example with { Id = id, Note = $"Gift {id}" })]
        };
        await using var context = Context(handler, out var messages);
        var page = context.Render<AdminGiftCodes>();
        page.WaitForAssertion(() => Assert.Equal(50, page.FindAll(".gift-item").Count));

        handler.LoadAnswer = Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await PressAsync(page, "Older");
        page.WaitForAssertion(() =>
        {
            Assert.Equal("Page 1", page.Find(".gift-pager span").TextContent);
            Assert.Equal("Gift 1", page.Find(".gift-item .gift-for").TextContent);
            Assert.Equal("Couldn't load the gift codes.", messages.Current?.Text);
        });

        handler.LoadAnswer = null;
        await page.InvokeAsync(messages.PressAsync);
        page.WaitForAssertion(() =>
        {
            Assert.Equal("Page 2", page.Find(".gift-pager span").TextContent);
            Assert.Equal("Gift 51", page.Find(".gift-item .gift-for").TextContent);
        });

        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() =>
        {
            Assert.Equal("Page 1", page.Find(".gift-pager span").TextContent);
            Assert.Single(page.FindAll(".gift-fresh"));
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public async Task Pager_IsHiddenWhenAllRowsFitOnOnePage(int count)
    {
        using var handler = new Handler(HttpStatusCode.NoContent)
        {
            Codes = [.. Enumerable.Range(1, count).Select(id => Handler.Example with { Id = id })]
        };
        await using var context = Context(handler, out _);
        var page = context.Render<AdminGiftCodes>();

        page.WaitForAssertion(() =>
        {
            Assert.Equal(count, page.FindAll(".gift-item").Count);
            Assert.Empty(page.FindAll(".gift-pager"));
        });
    }

    [Fact]
    public async Task EmptyList_ExplainsWhereCodesWillAppear()
    {
        using var handler = new Handler(HttpStatusCode.NoContent) { Codes = [] };
        await using var context = Context(handler, out _);
        var page = context.Render<AdminGiftCodes>();

        page.WaitForAssertion(() =>
        {
            Assert.Contains("No gift codes yet", page.Markup);
            Assert.Contains("The codes you create appear here.", page.Markup);
            Assert.Empty(page.FindAll(".gift-pager"));
        });

        handler.Codes = [Handler.Example];
        await PressAsync(page, "Refresh");
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".gift-item")));
    }

    [Fact]
    public async Task Revoke_ThatEndsDuringAFailedCreate_StillReloadsTheList()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        using var handler = new Handler(HttpStatusCode.NoContent) { CreateAnswer = answer.Task };
        await using var context = Context(handler, out _);
        var page = await RevokeAsync(context);

        var submit = page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Equal(1, handler.Creates));
        _clock.Advance(StatusMessagesSetup.UndoTime);
        page.WaitForAssertion(() => Assert.Equal(1, handler.Revokes));
        Assert.Equal(1, handler.Loads);

        answer.SetResult(new(HttpStatusCode.InternalServerError));
        await submit;

        page.WaitForAssertion(() => Assert.Equal(2, handler.Loads));
    }

    private static Task PressAsync(IRenderedComponent<AdminGiftCodes> page, string text) =>
        page.FindAll("button").Single(button => button.TextContent.Trim() == text).ClickAsync(new MouseEventArgs());

    private static List<AngleSharp.Dom.IElement> RevokeButtons(IRenderedComponent<AdminGiftCodes> page) =>
        [.. page.FindAll("button[aria-label^='Revoke ']")];

    private static async Task<IRenderedComponent<AdminGiftCodes>> RevokeAsync(BunitContext context)
    {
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
        public const string FullCode = "TEST-0000-0000-0000-0000-0000-NEW1";
        public static GiftCodeDto Example { get; } = new(3, "QX7Z", PricingLevel.Basic, null, GiftCodeState.Active,
            new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), 1, null, null, null, null);

        public GiftCodeDto[] Codes { get; set; } = [Example];
        public int Loads { get; private set; }
        public int Revokes { get; private set; }
        public int Creates { get; private set; }
        public GenerateGiftCode? LastRequest { get; private set; }
        public Task<HttpResponseMessage>? LoadAnswer { get; set; }
        public Task<HttpResponseMessage>? CreateAnswer { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Loads++;
                if (LoadAnswer is not null) return await LoadAnswer;
                var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri!.Query);
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(Codes.Skip(int.Parse(query["offset"].ToString())).Take(int.Parse(query["count"].ToString())).ToArray())
                };
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
            {
                Revokes++;
                return new(revokeStatus);
            }

            Creates++;
            LastRequest = await request.Content!.ReadFromJsonAsync<GenerateGiftCode>(cancellationToken);
            return CreateAnswer is null ? GeneratedResponse() : await CreateAnswer;
        }

        public HttpResponseMessage GeneratedResponse()
        {
            var code = Example with { Id = 99, CodeSuffix = "NEW1", PricingLevel = LastRequest!.PricingLevel, Note = LastRequest.Note };
            Codes = [code, .. Codes];
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new GeneratedGiftCode(FullCode, code)) };
        }
    }
}
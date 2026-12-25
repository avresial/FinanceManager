using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class AdminLabelPageTests
{
    private const string _labelName = "Invented label";
    private const string _suggestedName = "Invented suggestion";
    private const string _refusal = "Invented reason for the refusal.";

    [Fact]
    public async Task Remove_AsksFirst_AndSaysThatAllUsersAreAffected()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var (page, dialogs) = await AskToRemove(context);

        Assert.Contains(_labelName, dialogs.Markup);
        Assert.Contains("removed from all users' transactions", dialogs.Find(".mud-dialog").TextContent);
        Assert.Empty(handler.Deletes);

        await DialogButton(dialogs, "Cancel").ClickAsync(new MouseEventArgs());

        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-dialog")));
        Assert.Empty(handler.Deletes);
        Assert.Null(Messages(context).Current);
        Assert.Contains(_labelName, page.Markup);
    }

    [Fact]
    public async Task Remove_Confirmed_IsSentAtOnceWithoutUndo()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var (page, dialogs) = await AskToRemove(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.DoesNotContain(_labelName, page.Markup));
        Assert.Equal("/api/FinancialLabel/delete?id=5", Assert.Single(handler.Deletes));
        var message = Messages(context).Current!;
        Assert.Equal((StatusMessageKind.Done, $"{_labelName} removed."), (message.Kind, message.Text));
        Assert.Null(message.Action);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "The server could not do it.")]
    [InlineData(HttpStatusCode.Conflict, _refusal)]
    public async Task Remove_Failed_KeepsTheLabel_AndTryAgainSendsItWithoutAsking(HttpStatusCode status, string reason)
    {
        using var handler = new Handler(status);
        await using var context = Context(handler);
        var (page, dialogs) = await AskToRemove(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal($"{_labelName} was not removed. {reason}", Messages(context).Current?.Text));
        Assert.Equal("Try again", Messages(context).Current!.ActionName);
        Assert.Contains(_labelName, page.Markup);

        handler.DeleteStatus = HttpStatusCode.OK;
        await page.InvokeAsync(Messages(context).PressAsync);

        page.WaitForAssertion(() => Assert.DoesNotContain(_labelName, page.Markup));
        Assert.Equal(2, handler.Deletes.Count);
        Assert.Equal($"{_labelName} removed.", Messages(context).Current?.Text);
    }

    [Fact]
    public async Task AddSuggestion_RefusedByTheServer_ShowsTheReasonAndKeepsTheSuggestion()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var page = context.Render<AdminLabelPage>();
        page.WaitForAssertion(() => Assert.Contains(_labelName, page.Markup));

        await PageButton(page, "AI suggestions").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => Assert.Contains(_suggestedName, page.Markup));
        await PageButton(page, "Add").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal((StatusMessageKind.Problem, _refusal), (Messages(context).Current!.Kind, Messages(context).Current!.Text)));
        Assert.Contains(_suggestedName, page.Markup);
        Assert.False(PageButton(page, "Add").HasAttribute("disabled"));
    }

    private static AngleSharp.Dom.IElement PageButton(IRenderedComponent<AdminLabelPage> page, string text) =>
        page.FindAll("button").Single(x => x.TextContent.Trim() == text);

    private static StatusMessages Messages(BunitContext context) => context.Services.GetRequiredService<StatusMessages>();

    private static AngleSharp.Dom.IElement DialogButton(IRenderedComponent<MudDialogProvider> dialogs, string text) =>
        dialogs.FindAll(".mud-dialog button").Single(x => x.TextContent.Trim() == text);

    private static async Task<(IRenderedComponent<AdminLabelPage> Page, IRenderedComponent<MudDialogProvider> Dialogs)> AskToRemove(BunitContext context)
    {
        var dialogs = context.Render<MudDialogProvider>();
        var page = context.Render<AdminLabelPage>();
        page.WaitForAssertion(() => Assert.Contains(_labelName, page.Markup));

        var menu = page.FindComponent<MudMenu>();
        await menu.InvokeAsync(() => menu.Instance.OpenMenuAsync(new MouseEventArgs()));
        var popovers = context.Render<MudPopoverProvider>();
        // Not awaited: the click ends only when the question is answered.
        _ = popovers.FindAll(".mud-menu-item").Single(x => x.TextContent.Trim() == "Remove").ClickAsync(new MouseEventArgs());
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(".mud-dialog button")));
        return (page, dialogs);
    }

    private static BunitContext Context(HttpMessageHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages();
        context.Services.AddSingleton(new FinancialLabelHttpClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        return context;
    }

    private sealed class Handler(HttpStatusCode deleteStatus) : HttpMessageHandler
    {
        public List<string> Deletes { get; } = [];
        public HttpStatusCode DeleteStatus { get; set; } = deleteStatus;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Delete)
            {
                Deletes.Add(request.RequestUri!.PathAndQuery);
                return Task.FromResult(new HttpResponseMessage(DeleteStatus)
                {
                    Content = DeleteStatus == HttpStatusCode.Conflict ? new StringContent(_refusal) : JsonContent.Create(true)
                });
            }

            if (request.Method == HttpMethod.Post)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent(_refusal) });

            if (request.RequestUri!.AbsolutePath.EndsWith("/suggestions", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[] { new LabelSuggestion(_suggestedName, "Invented rationale", []) })
                });

            var isCount = request.RequestUri!.AbsolutePath.EndsWith("/get-count", StringComparison.Ordinal);
            FinancialLabel[] labels = [new() { Id = 5, Name = _labelName }];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = isCount ? JsonContent.Create(labels.Length) : JsonContent.Create(labels)
            });
        }
    }
}
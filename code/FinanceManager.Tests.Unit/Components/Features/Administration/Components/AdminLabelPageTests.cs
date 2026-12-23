using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Domain.Labels.Entities;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Extensions;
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
    public async Task Remove_Cancelled_DeletesNothing()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var (page, dialogs) = await OpenRemoveDialog(context);

        Assert.Contains(_labelName, dialogs.Find(".mud-dialog").TextContent);
        // Escape itself is handled in JavaScript, so only the option can be checked here.
        Assert.True(dialogs.FindComponent<MudDialogContainer>().Instance.GetState(x => x.Options).CloseOnEscapeKey);
        await DialogButton(dialogs, "Cancel").ClickAsync(new MouseEventArgs());

        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-dialog")));
        Assert.Empty(handler.Deletes);
        Assert.Contains(_labelName, page.Markup);
    }

    [Fact]
    public async Task Remove_Confirmed_DeletesTheNamedLabelOnce()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var (page, dialogs) = await OpenRemoveDialog(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.DoesNotContain(_labelName, page.Markup));
        Assert.Equal("/api/FinancialLabel/delete?id=5", Assert.Single(handler.Deletes));
    }

    [Fact]
    public async Task Remove_ConfirmedButFailed_ShowsErrorAndKeepsLabel()
    {
        using var handler = new Handler(HttpStatusCode.InternalServerError);
        await using var context = Context(handler);
        var (page, dialogs) = await OpenRemoveDialog(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Contains("Failed to delete label 5", page.Markup));
        Assert.Contains(_labelName, page.Markup);
    }

    [Fact]
    public async Task Remove_RefusedByTheServer_ShowsTheReasonAndKeepsLabel()
    {
        using var handler = new Handler(HttpStatusCode.Conflict);
        await using var context = Context(handler);
        var (page, dialogs) = await OpenRemoveDialog(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal(_refusal, page.Find(".mud-alert-message").TextContent.Trim()));
        Assert.Contains(_labelName, page.Markup);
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

        var snackbar = Assert.Single(context.Services.GetRequiredService<ISnackbar>().ShownSnackbars);
        Assert.Equal((_refusal, Severity.Error), (snackbar.Message, snackbar.Severity));
        Assert.Contains(_suggestedName, page.Markup);
        Assert.False(PageButton(page, "Add").HasAttribute("disabled"));
    }

    private static AngleSharp.Dom.IElement PageButton(IRenderedComponent<AdminLabelPage> page, string text) =>
        page.FindAll("button").Single(x => x.TextContent.Trim() == text);

    private static async Task<(IRenderedComponent<AdminLabelPage> Page, IRenderedComponent<MudDialogProvider> Dialogs)> OpenRemoveDialog(BunitContext context)
    {
        var dialogs = context.Render<MudDialogProvider>();
        var page = context.Render<AdminLabelPage>();
        page.WaitForAssertion(() => Assert.Contains(_labelName, page.Markup));

        var menu = page.FindComponent<MudMenu>();
        await menu.InvokeAsync(() => menu.Instance.OpenMenuAsync(new MouseEventArgs()));
        var popovers = context.Render<MudPopoverProvider>();
        // The click stays pending until the dialog closes, so it is not awaited here.
        _ = popovers.FindAll(".mud-menu-item").Single(x => x.TextContent.Trim() == "Remove").ClickAsync(new MouseEventArgs());
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(".mud-dialog")));
        return (page, dialogs);
    }

    private static AngleSharp.Dom.IElement DialogButton(IRenderedComponent<MudDialogProvider> dialogs, string text) =>
        dialogs.FindAll("button").Single(x => x.TextContent.Trim() == text);

    private static BunitContext Context(HttpMessageHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddSingleton(new FinancialLabelHttpClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        return context;
    }

    private sealed class Handler(HttpStatusCode deleteStatus) : HttpMessageHandler
    {
        public List<string> Deletes { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Delete)
            {
                Deletes.Add(request.RequestUri!.PathAndQuery);
                return Task.FromResult(new HttpResponseMessage(deleteStatus)
                {
                    Content = deleteStatus == HttpStatusCode.Conflict ? new StringContent(_refusal) : JsonContent.Create(true)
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
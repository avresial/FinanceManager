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
    private readonly ManualTimeProvider _clock = new();

    [Fact]
    public async Task Remove_TakesTheLabelOffTheList_AndIsSentOnceWhenUndoIsOver()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var page = await RemoveLabel(context);

        Assert.Equal($"{_labelName} deleted.", Messages(context).Current?.Text);
        Assert.Empty(handler.Deletes);

        _clock.Advance(StatusMessagesSetup.UndoTime);

        Assert.Equal("/api/FinancialLabel/delete?id=5", Assert.Single(handler.Deletes));
        Assert.DoesNotContain(_labelName, page.Markup);
    }

    [Fact]
    public async Task Remove_Undone_BringsTheLabelBackAndDeletesNothing()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var page = await RemoveLabel(context);

        await page.InvokeAsync(Messages(context).PressAsync);
        _clock.Advance(StatusMessagesSetup.UndoTime);

        page.WaitForAssertion(() => Assert.Contains(_labelName, page.Markup));
        Assert.Empty(handler.Deletes);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "The server could not do it.")]
    [InlineData(HttpStatusCode.Conflict, _refusal)]
    public async Task Remove_Failed_BringsTheLabelBackAndSaysWhy(HttpStatusCode status, string reason)
    {
        using var handler = new Handler(status);
        await using var context = Context(handler);
        var page = await RemoveLabel(context);

        _clock.Advance(StatusMessagesSetup.UndoTime);

        page.WaitForAssertion(() => Assert.Contains(_labelName, page.Markup));
        Assert.Equal($"{_labelName} was not deleted. {reason}", Messages(context).Current?.Text);
    }

    [Fact]
    public async Task AddSuggestion_SendsTheHeldDeleteFirst()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = Context(handler);
        var page = await RemoveLabel(context);

        await PageButton(page, "AI suggestions").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => Assert.Contains(_suggestedName, page.Markup));
        Assert.Empty(handler.Deletes);
        await PageButton(page, "Add").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal(["DELETE", "POST"], handler.Changes));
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

    private static async Task<IRenderedComponent<AdminLabelPage>> RemoveLabel(BunitContext context)
    {
        var page = context.Render<AdminLabelPage>();
        page.WaitForAssertion(() => Assert.Contains(_labelName, page.Markup));

        var menu = page.FindComponent<MudMenu>();
        await menu.InvokeAsync(() => menu.Instance.OpenMenuAsync(new MouseEventArgs()));
        var popovers = context.Render<MudPopoverProvider>();
        await popovers.FindAll(".mud-menu-item").Single(x => x.TextContent.Trim() == "Remove").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => Assert.DoesNotContain(_labelName, page.Markup));
        return page;
    }

    private BunitContext Context(HttpMessageHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages(_clock);
        context.Services.AddSingleton(new FinancialLabelHttpClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        return context;
    }

    private sealed class Handler(HttpStatusCode deleteStatus) : HttpMessageHandler
    {
        public List<string> Deletes { get; } = [];
        public List<string> Changes { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) Changes.Add(request.Method.Method);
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
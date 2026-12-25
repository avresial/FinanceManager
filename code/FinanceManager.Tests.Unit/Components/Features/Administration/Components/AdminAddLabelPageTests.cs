using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class AdminAddLabelPageTests
{
    private const string _reason = "Invented reason for the refusal.";

    [Theory]
    [InlineData(HttpStatusCode.OK, "Added new label successfully.")]
    [InlineData(HttpStatusCode.Conflict, _reason)]
    [InlineData(HttpStatusCode.InternalServerError, "Adding label failed.")]
    public async Task Add_ShowsTheOutcome(HttpStatusCode status, string expected)
    {
        using var handler = new Handler(status);
        await using var context = Context(handler);
        var page = context.Render<AdminAddLabelPage>();

        await Submit(page);

        page.WaitForAssertion(() => Assert.Equal(expected, Messages(context).Current?.Text));
    }

    [Fact]
    public async Task Add_RefusedAfterASuccess_ShowsOnlyTheReason()
    {
        using var handler = new Handler(HttpStatusCode.OK, HttpStatusCode.Conflict);
        await using var context = Context(handler);
        var page = context.Render<AdminAddLabelPage>();

        await Submit(page);
        await Submit(page);

        page.WaitForAssertion(() => Assert.Equal(_reason, Messages(context).Current?.Text));
    }

    [Fact]
    public async Task Title_LeadsBackToTheLabels()
    {
        using var handler = new Handler();
        await using var context = Context(handler);
        var appBar = context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-title"));

        context.Render<AdminAddLabelPage>();

        Assert.Equal("Add label", appBar.Find("h1").TextContent);
        Assert.Equal("Admin/Labels", appBar.Find("[data-testid='page-back']").GetAttribute("href"));
    }

    private static StatusMessages Messages(BunitContext context) => context.Services.GetRequiredService<StatusMessages>();

    private static async Task Submit(IRenderedComponent<AdminAddLabelPage> page)
    {
        await page.Find("input").ChangeAsync(new() { Value = "Invented label" });
        page.WaitForAssertion(() => Assert.False(AddButton(page).HasAttribute("disabled")));
        await AddButton(page).ClickAsync(new MouseEventArgs());
    }

    private static AngleSharp.Dom.IElement AddButton(IRenderedComponent<AdminAddLabelPage> page) =>
        page.FindAll("button").Single(x => x.TextContent.Trim() == "Add");

    private static BunitContext Context(HttpMessageHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages();
        context.Services.AddSingleton(new FinancialLabelHttpClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        return context;
    }

    private sealed class Handler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        private int _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var status = statuses[_requests++];
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = status == HttpStatusCode.OK ? JsonContent.Create(true) : new StringContent(_reason)
            });
        }
    }
}
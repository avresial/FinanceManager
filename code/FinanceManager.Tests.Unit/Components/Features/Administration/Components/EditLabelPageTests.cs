using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class EditLabelPageTests
{
    private const string _reason = "Invented reason for the refusal.";

    [Theory]
    [InlineData(HttpStatusCode.Conflict, _reason)]
    [InlineData(HttpStatusCode.InternalServerError, "Failed to change name.")]
    public async Task UpdateName_NotSaved_ShowsWhy(HttpStatusCode status, string expected)
    {
        using var handler = new Handler(status);
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var messages = context.AddStatusMessages();
        context.Services.AddSingleton(new FinancialLabelHttpClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        context.Render<MudPopoverProvider>();
        var appBar = context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-title"));
        var page = context.Render<EditLabelPage>(parameters => parameters.Add(x => x.LabelId, 5));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("input")));

        await page.Find("input").ChangeAsync(new() { Value = "Income" });
        await page.FindAll("button").Single(x => x.TextContent.Trim() == "Update name").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal(expected, messages.Current?.Text));
        Assert.Equal("Salary", appBar.Find("h1").TextContent);
        Assert.Equal("Admin/Labels", appBar.Find("[data-testid='page-back']").GetAttribute("href"));
    }

    [Fact]
    public async Task UpdateName_Saved_ShowsTheNameWithoutSurroundingSpaces()
    {
        using var handler = new Handler(HttpStatusCode.OK);
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var messages = context.AddStatusMessages();
        context.Services.AddSingleton(new FinancialLabelHttpClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        context.Render<MudPopoverProvider>();
        var appBar = context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-title"));
        var page = context.Render<EditLabelPage>(parameters => parameters.Add(x => x.LabelId, 5));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("input")));

        await page.Find("input").ChangeAsync(new() { Value = " SALARY " });
        await page.FindAll("button").Single(x => x.TextContent.Trim() == "Update name").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal("SALARY", appBar.Find("h1").TextContent));
        Assert.Equal("Name changed successfully.", messages.Current?.Text);
    }

    private sealed class Handler(HttpStatusCode updateStatus) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.Method == HttpMethod.Post
                ? new HttpResponseMessage(updateStatus) { Content = new StringContent(_reason) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new FinancialLabel { Id = 5, Name = "Salary" }) });
    }
}
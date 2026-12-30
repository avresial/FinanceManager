using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Administration.Logging;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

public sealed class AdminLogsPageTests
{
    [Fact]
    public async Task List_StaysBesideTheCard_BeforeAndAfterItOpens()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages();
        context.Services.AddSingleton(Mock.Of<ILoginService>());
        using var http = new HttpClient(new Handler()) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new AdminLogsHttpClient(http));
        var page = context.Render<AdminLogsPage>();
        page.WaitForElement("[data-log-row]", TimeSpan.FromSeconds(30));
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await page.Find("[data-log-row]").ClickAsync(new());
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await page.InvokeAsync(page.Instance.CloseFromKeyboardAsync);
        Assert.Equal("false", page.Find(".fm-logs-panel").GetAttribute("data-open"));
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    Items = new[] { new LogEntryDto(1, DateTime.UtcNow, LogSeverity.Error, "Cat", "msg", null, null, null) },
                    TotalCount = 1
                })
            });
    }
}
using Bunit;
using FinanceManager.Application.Alerts.Models;
using FinanceManager.Components.Features.Alerts.HttpClients;
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Insights.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Insights.Entities;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards;

[Trait("Category", "Unit")]
public sealed class WorthALookCardTests
{
    private const string _key = "worth-a-look:v1:7:1";
    private readonly Mock<ISnapshotService> _store = new();
    private readonly Handler _handler = new();
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(2, "4 others are fine")]
    [InlineData(5, "See all 8 limits")]
    public async Task CountsAllPassedAndLinksToEachAlert(int passed, string link)
    {
        _handler.Limits = [.. Enumerable.Range(0, 8).Select(i => new AlertLimit(Guid.NewGuid(), $"Limit {i}", i < passed,
            AlertComparisonOperator.GreaterThan, i < 6 ? 1m : null, i < 6 ? 15 : null, 10))];
        await using var context = Context();
        var cut = context.Render<WorthALookCard>();

        cut.WaitForAssertion(() => Assert.Contains($"{passed} of 8 limits passed", cut.Markup), _timeout);
        Assert.Equal(link, cut.Find(".others").TextContent);
        Assert.Equal("Alerts", cut.Find(".others").GetAttribute("href"));
        Assert.Equal(6, cut.FindAll(".track").Count);
        Assert.Equal(_handler.Limits.Select(x => $"Alerts?alert={x.Id}"), cut.FindAll(".limit").Select(x => x.GetAttribute("href")));
        Assert.Empty(cut.FindAll(".notes"));
    }

    [Fact]
    public async Task NotesWaitForUserAndWrapInBothDirections()
    {
        _handler.Notes = [new() { Id = 1, Title = "First" }, new() { Id = 2, Title = "Second" }];
        await using var context = Context();
        var cut = context.Render<WorthALookCard>();
        cut.WaitForAssertion(() => Assert.Contains("First", cut.Markup), _timeout);
        Assert.Equal("Alerts?alert=new", cut.Find(".empty a").GetAttribute("href"));
        await cut.InvokeAsync(() => cut.Find("[aria-label='Previous note']").Click());
        Assert.Contains("Second", cut.Markup);
        Assert.DoesNotContain("First", cut.Markup);
        await cut.InvokeAsync(() => cut.Find("[aria-label='Next note']").Click());
        Assert.Contains("First", cut.Markup);
        Assert.Equal(2, _handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureOfEitherRequestKeepsSnapshotAndRetryCanClearIt(bool failLimits)
    {
        _store.Setup(x => x.GetAsync<WorthALookSnapshot>(_key)).ReturnsAsync(new WorthALookSnapshot
        {
            UserId = 7,
            CurrencyId = 1,
            Content = new([], [new() { Id = 3, Title = "Saved" }])
        });
        _handler.FailLimits = failLimits;
        await using var context = Context();
        var cut = context.Render<WorthALookCard>();
        cut.WaitForAssertion(() => Assert.Contains("Try again", cut.Markup), _timeout);
        Assert.Contains("Saved", cut.Markup);
        _store.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<WorthALookSnapshot>()), Times.Never);

        _handler.FailLimits = null;
        await cut.InvokeAsync(() => cut.Find(".problem button").Click());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".notes,.problem")), _timeout);
        Assert.Contains("No limits yet", cut.Markup);
        _store.Verify(x => x.SetAsync(_key, It.Is<WorthALookSnapshot>(s => s.Content!.Notes.Count == 0)), Times.Once);
    }

    [Fact]
    public async Task WrongCurrencyIsNotPaintedAndBlockingFailureOffersRetry()
    {
        _store.Setup(x => x.GetAsync<WorthALookSnapshot>(_key)).ReturnsAsync(new WorthALookSnapshot
        {
            UserId = 7,
            CurrencyId = 0,
            Content = new([], [new() { Title = "Wrong" }])
        });
        _handler.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.FailLimits = true;
        await using var context = Context();
        var cut = context.Render<WorthALookCard>();
        cut.WaitForAssertion(() => Assert.Equal(2, _handler.Requests), _timeout);
        Assert.NotEmpty(cut.FindAll(".loading"));
        _handler.Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Contains("Try again", cut.Markup), _timeout);
        Assert.DoesNotContain("Wrong", cut.Markup);
        Assert.Empty(cut.FindAll(".empty"));
    }

    private BunitContext Context()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        context.AddStatusMessages();
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 7, UserName = "demo", Password = "", UserRole = UserRole.User });
        context.Services.AddSingleton(login.Object);
        var settings = new Mock<ISettingsService>();
        settings.Setup(x => x.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.USD);
        context.Services.AddSingleton(settings.Object);
        var client = new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new FinancialAlertsHttpClient(client));
        context.Services.AddSingleton(new FinancialInsightsHttpClient(client));
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(new SnapshotRefreshCoordinator(_store.Object, NullLogger<SnapshotRefreshCoordinator>.Instance));
        return context;
    }

    private sealed class Handler : HttpMessageHandler
    {
        public List<AlertLimit> Limits { get; set; } = [];
        public List<FinancialInsight> Notes { get; set; } = [];
        public bool? FailLimits { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (Gate is not null) await Gate.Task.WaitAsync(cancellationToken);
            var limits = request.RequestUri!.AbsolutePath == "/api/FinancialAlerts/limits/1";
            if (FailLimits == limits) return new(HttpStatusCode.InternalServerError);
            return new(HttpStatusCode.OK) { Content = limits ? JsonContent.Create(Limits) : JsonContent.Create(Notes) };
        }
    }
}
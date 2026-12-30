using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards.Assets;

[Trait("Category", "Unit")]
public class MonthlyInvestingCardTests
{
    private readonly Mock<ISnapshotService> _snapshots = new();
    private static readonly DateOnly _first = CalendarMonth.Of(DateTime.UtcNow).FirstDay.AddMonths(-11);
    private static readonly string _key = $"monthly-investing:v1:1:{DefaultCurrency.PLN.Id}";

    [Fact]
    public async Task LoadingThenError_RetryReplacesErrorWithEmptyResult()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        int calls = 0;
        await using var context = CreateContext(new Handler(() => ++calls == 1 ? pending.Task :
            Task.FromResult(Response(new(_first, new decimal[12], 0, 0, [])))));
        var card = context.Render<MonthlyInvestingCard>();
        Assert.NotNull(card.Find("[role=status]"));
        pending.SetResult(new(HttpStatusCode.ServiceUnavailable));
        card.WaitForAssertion(() => Assert.Contains("Try again", card.Markup));
        card.Find("[role=alert] button").Click();
        card.WaitForAssertion(() => Assert.Contains("No investments", card.Markup));
        Assert.Equal(2, calls);
        _snapshots.Verify(x => x.SetAsync(_key, It.Is<MonthlyInvestingSnapshot>(s => s.Model!.MonthsAveraged == 0)), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaintsSnapshot_SelectionSurvivesRefreshAndFailure(bool fails)
    {
        var amounts = new decimal[12];
        amounts[0] = -125.25m;
        var model = new MonthlyInvesting(_first, amounts, 12, 0, ["EUR"]);
        _snapshots.Setup(s => s.GetAsync<MonthlyInvestingSnapshot>(_key)).ReturnsAsync(new MonthlyInvestingSnapshot
        {
            SchemaVersion = 1,
            UserId = 1,
            CurrencyId = DefaultCurrency.PLN.Id,
            Model = model
        });
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        await using var context = CreateContext(new Handler(() => pending.Task));
        var card = context.Render<MonthlyInvestingCard>();
        Assert.Equal(12, card.FindAll(".month").Count);
        Assert.Contains("Skipped EUR", card.Markup);
        card.Find(".month").Click();
        Assert.Contains("-125.25 PLN", card.Find(".detail").TextContent);
        var fresh = amounts.ToArray();
        fresh[0] = -300;
        var renders = card.RenderCount;
        pending.SetResult(fails ? new(HttpStatusCode.BadGateway) : Response(model with { Amounts = fresh }));
        await card.WaitForStateAsync(() => card.RenderCount > renders);
        card.WaitForAssertion(() => Assert.Contains(fails ? "-125.25 PLN" : "-300.00 PLN", card.Find(".detail").TextContent));
        Assert.Single(card.FindAll(".sale"));
    }

    [Theory]
    [InlineData(0, 1, 0, true)]
    [InlineData(-1, 1, 0, false)]
    [InlineData(0, 2, 0, false)]
    [InlineData(0, 1, 1, false)]
    public async Task RevalidatesWithoutRewritingEqualContent_RejectsWrongScope(int offset, int userId, int currencyOffset, bool matches)
    {
        var model = new MonthlyInvesting(_first, Enumerable.Repeat(10m, 12).ToArray(), 12, 12, []);
        _snapshots.Setup(s => s.GetAsync<MonthlyInvestingSnapshot>(_key)).ReturnsAsync(new MonthlyInvestingSnapshot
        {
            SchemaVersion = 1,
            UserId = userId,
            CurrencyId = DefaultCurrency.PLN.Id + currencyOffset,
            Model = model with { FirstMonth = _first.AddMonths(offset) }
        });
        int calls = 0;
        await using var context = CreateContext(new Handler(() =>
        {
            calls++;
            return Task.FromResult(Response(model));
        }));
        var card = context.Render<MonthlyInvestingCard>();
        card.WaitForAssertion(() => Assert.Equal(12, card.FindAll(".month").Count));
        Assert.Equal(1, calls);
        _snapshots.Verify(s => s.SetAsync(_key, It.IsAny<MonthlyInvestingSnapshot>()), matches ? Times.Never() : Times.Once());
    }

    private static HttpResponseMessage Response(MonthlyInvesting model) => new(HttpStatusCode.OK) { Content = JsonContent.Create(model) };

    private sealed class Handler(Func<Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send().WaitAsync(cancellationToken);
    }

    private BunitContext CreateContext(Handler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var settings = new Mock<ISettingsService>();
        settings.Setup(x => x.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(() => new UserSession { UserId = 1, UserName = "tester", Password = "", UserRole = UserRole.User });
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(new SnapshotRefreshCoordinator(_snapshots.Object, NullLogger<SnapshotRefreshCoordinator>.Instance));
        context.Services.AddSingleton(handler);
        context.Services.AddSingleton(new MoneyFlowHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }));
        return context;
    }
}
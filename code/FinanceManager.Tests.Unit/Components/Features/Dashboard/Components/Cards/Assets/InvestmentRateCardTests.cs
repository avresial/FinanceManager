using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards.Assets;

[Trait("Category", "Unit")]
public class InvestmentRateCardTests
{
    private readonly Mock<ISnapshotService> _snapshots = new();
    private static readonly DateOnly _first = CalendarMonth.Of(DateTime.UtcNow).FirstDay.AddMonths(-11);
    private static readonly string _key = $"salary-investment-rate:v1:1:{DefaultCurrency.PLN.Id}";

    [Fact]
    public async Task ShowsRateOfTheCurrentMonth_AndAmountsOfTheChosenMonth()
    {
        var salaries = Repeat(1000);
        var invested = Repeat(250);
        (salaries[0], invested[0]) = (2000, 9000);
        invested[1] = -100;
        await using var context = CreateContext(salaries, invested, ["XYZ"]);

        var card = context.Render<InvestmentRateCard>();

        card.WaitForAssertion(() => Assert.Contains("25.00%", card.Find(".summary").TextContent));
        Assert.Contains("+250.00 PLN", card.Find(".amounts").TextContent);
        Assert.Contains("Skipped XYZ", card.Markup);
        Assert.Single(card.FindAll(".sale"));
        var oldest = card.FindAll(".month")[0];
        Assert.Contains(">300%", oldest.TextContent);
        Assert.EndsWith("450.00%", oldest.GetAttribute("aria-label"));

        oldest.Click();

        Assert.Contains("2,000.00 PLN", card.Find(".amounts").TextContent);
        Assert.Contains("+9,000.00 PLN", card.Find(".amounts").TextContent);
        Assert.Contains("25.00%", card.Find(".summary").TextContent);
    }

    [Fact]
    public async Task CurrentMonthWithoutSalary_SaysWhyThereIsNoRate()
    {
        var salaries = Repeat(1000);
        salaries[11] = 0;
        await using var context = CreateContext(salaries, Repeat(100));

        var card = context.Render<InvestmentRateCard>();

        card.WaitForAssertion(() => Assert.Contains("No rate yet", card.Find(".summary").TextContent));
        Assert.Contains("no salary in", card.Find(".summary").TextContent);
        var current = card.FindAll(".month")[11];
        Assert.Contains("–", current.TextContent);
        Assert.EndsWith("no salary, so no rate", current.GetAttribute("aria-label"));
        Assert.DoesNotContain("0.00%", card.Find(".summary").TextContent);
    }

    [Fact]
    public async Task NoSalaryInAnyMonth_ExplainsInsteadOfShowingARate()
    {
        await using var context = CreateContext(Repeat(0), Repeat(100));

        var card = context.Render<InvestmentRateCard>();

        card.WaitForAssertion(() => Assert.Contains("No salary in the last 12 months", card.Markup));
        Assert.Contains("label Salary", card.Markup);
        Assert.DoesNotContain("%</", card.Markup);
        Assert.Empty(card.FindAll(".month"));
    }

    [Fact]
    public async Task SalaryWithoutInvestments_ShowsEmptyMessage()
    {
        await using var context = CreateContext(Repeat(1000), Repeat(0));

        var card = context.Render<InvestmentRateCard>();

        card.WaitForAssertion(() => Assert.Contains("No investments to show", card.Markup));
        Assert.Empty(card.FindAll(".month"));
    }

    [Theory]
    [InlineData("GetMonthlySavingsRate")]
    [InlineData("GetMonthlyInvesting")]
    public async Task EitherRequestFailing_ShowsErrorAndRetryLoadsTheCard(string failing)
    {
        var fails = true;
        await using var context = CreateContext(path => fails && path.EndsWith(failing, StringComparison.Ordinal)
            ? new(HttpStatusCode.ServiceUnavailable)
            : Respond(path, Repeat(1000), Repeat(250), []));
        var card = context.Render<InvestmentRateCard>();
        card.WaitForAssertion(() => Assert.Contains("Investment rate unavailable", card.Markup));
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<InvestmentRateCardSnapshot>()), Times.Never);

        fails = false;
        card.Find("[role=alert] button").Click();

        card.WaitForAssertion(() => Assert.Contains("25.00%", card.Find(".summary").TextContent));
        // The write follows the paint.
        card.WaitForAssertion(() => _snapshots.Verify(x => x.SetAsync(_key, It.Is<InvestmentRateCardSnapshot>(s => s.Model!.Salaries[11] == 1000)), Times.Once));
    }

    [Theory]
    [InlineData(0, 1, 0, true)]
    [InlineData(-1, 1, 0, false)]
    [InlineData(0, 2, 0, false)]
    [InlineData(0, 1, 1, false)]
    public async Task PaintsOnlyAMatchingSnapshotBeforeTheAnswer(int monthOffset, int userId, int currencyOffset, bool matches)
    {
        _snapshots.Setup(s => s.GetAsync<InvestmentRateCardSnapshot>(_key)).ReturnsAsync(new InvestmentRateCardSnapshot
        {
            SchemaVersion = 1,
            UserId = userId,
            CurrencyId = DefaultCurrency.PLN.Id + currencyOffset,
            Model = new(_first.AddMonths(monthOffset), Repeat(1000), Repeat(250), []),
        });
        var pending = new TaskCompletionSource();
        await using var context = CreateContext(path => Respond(path, Repeat(1000), Repeat(250), []), pending.Task);

        var card = context.Render<InvestmentRateCard>();

        Assert.Equal(matches ? 12 : 0, card.FindAll(".month").Count);
        Assert.Equal(matches ? 0 : 1, card.FindAll("[role=status]").Count);
        pending.SetResult();
        card.WaitForAssertion(() => Assert.Equal(12, card.FindAll(".month").Count));
        // The write follows the paint.
        card.WaitForAssertion(() => _snapshots.Verify(s => s.SetAsync(_key, It.IsAny<InvestmentRateCardSnapshot>()), matches ? Times.Never() : Times.Once()));
    }

    private static decimal[] Repeat(decimal value) => [.. Enumerable.Repeat(value, 12)];

    private static HttpResponseMessage Respond(string path, decimal[] salaries, decimal[] invested, string[] skipped) => new(HttpStatusCode.OK)
    {
        Content = path.EndsWith("GetMonthlyInvesting", StringComparison.Ordinal)
            ? JsonContent.Create(new MonthlyInvesting(_first, invested, 12, 0, skipped))
            : JsonContent.Create(salaries.Select((salary, index) =>
                new SavingsRate { Start = CalendarMonth.Of(_first.AddMonths(index)).Start(), Salary = salary }))
    };

    private BunitContext CreateContext(decimal[] salaries, decimal[] invested, string[]? skipped = null) =>
        CreateContext(path => Respond(path, salaries, invested, skipped ?? []));

    private BunitContext CreateContext(Func<string, HttpResponseMessage> respond, Task? gate = null)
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
        context.Services.AddSingleton(new MoneyFlowHttpClient(new HttpClient(new Handler(respond, gate ?? Task.CompletedTask)) { BaseAddress = new Uri("http://localhost/") }));
        return context;
    }

    private sealed class Handler(Func<string, HttpResponseMessage> respond, Task gate) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken);
            return respond(request.RequestUri!.AbsolutePath);
        }
    }
}
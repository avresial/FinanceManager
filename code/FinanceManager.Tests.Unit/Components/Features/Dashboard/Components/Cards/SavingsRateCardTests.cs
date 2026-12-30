using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards;

[Trait("Category", "Unit")]
public sealed class SavingsRateCardTests : IAsyncDisposable
{
    private static readonly DateTime _asOf = new(2026, 7, 20, 13, 45, 30, DateTimeKind.Utc);
    private static readonly string _key = $"savings-rate-card:v2:1:{DefaultCurrency.PLN.Id}:12";
    private readonly Mock<ISnapshotService> _snapshots = new();
    private readonly List<BunitContext> _contexts = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var context in _contexts) await context.DisposeAsync();
    }

    [Fact]
    public async Task VisitFetchesAllTwelveMonths_AndPersistsRenderedValuesWithExactAsOfMetadata()
    {
        var handler = new SavingsRateHandler(_ => Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 25m, 10m)));
        await using var context = CreateContext(handler);
        var card = await RenderAndStartRefresh(context);

        Assert.Equal(1, handler.Count);
        Assert.Contains("GetMonthlySavingsRate", handler.RequestPaths.Single(), StringComparison.Ordinal);
        Assert.Equal(new DateTime(2025, 8, 1, 0, 0, 0, DateTimeKind.Utc), handler.StartDates.Single());
        Assert.Equal(_asOf, handler.EndDates.Single());
        _snapshots.Verify(x => x.SetAsync(_key, It.Is<SavingsRateCardSnapshot>(snapshot =>
            snapshot.UserId == 1 && snapshot.CurrencyId == DefaultCurrency.PLN.Id
            && snapshot.HorizonMonths == 12 && snapshot.AsOfMonth == new DateOnly(2026, 7, 1)
            && snapshot.AsOfDateTime == _asOf && snapshot.Model!.Months.Count == 12
            && snapshot.Model.Months.All(month => month == new SavingsRateMonthModel(month.Month, 100m, 25m, 10m)))), Times.Once);
    }

    [Fact]
    public async Task NewAuthenticatedMount_PaintsSnapshotBeforeFreshRequestsAndRefreshesAgainOnNextVisit()
    {
        var asOfMonth = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        var firstMonth = asOfMonth.AddMonths(-11);
        StoredForMonth(25m, asOfMonth);
        var firstHandler = new SavingsRateHandler(_ => Response(UniformMonths(firstMonth, 100m, 25m, 0m)), defer: true);
        await using var firstContext = CreateContext(firstHandler);
        var first = RenderAuthenticated(firstContext);
        await firstHandler.WaitForPendingAsync(1);
        Assert.Equal(1, firstHandler.PendingCount);
        Assert.Equal("25.00", Spent(first));

        firstHandler.CompleteAll();
        first.WaitForState(() => IsLoaded(first), TimeSpan.FromSeconds(30));
        await firstContext.DisposeComponentsAsync();

        var secondHandler = new SavingsRateHandler(_ => Response(UniformMonths(firstMonth, 100m, 25m, 0m)));
        await using var secondContext = CreateContext(secondHandler);
        var second = RenderAuthenticated(secondContext);
        second.WaitForState(() => IsLoaded(second), TimeSpan.FromSeconds(30));
        Assert.Equal(1, secondHandler.Count);
    }

    [Fact]
    public async Task EqualRenderedMonths_DoNotWriteWhenCaptureClockAndDecimalScaleDiffer()
    {
        Stored(25.000m);
        var handler = new SavingsRateHandler(_ => Response(UniformMonths(new DateOnly(2025, 8, 1), 100.00m, 25.00m, 0m)), defer: true);
        await using var context = CreateContext(handler);
        var card = Render(context);
        Authenticate(context);
        card.Instance.AsOfDate = _asOf;
        var refresh = card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());
        await handler.WaitForPendingAsync(1);
        Assert.Equal(1, handler.PendingCount);

        handler.CompleteAll();
        await refresh;

        Assert.Equal(1, handler.Count);
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<SavingsRateCardSnapshot>()), Times.Never);
        Assert.Equal("75.0% kept", Rates(card)[0]);
    }

    [Fact]
    public async Task ChangedRenderedMonth_WritesSnapshot()
    {
        Stored(25m);
        var months = UniformMonths(new DateOnly(2025, 8, 1), 100m, 25m, 0m);
        months[^1].Spending = 30m;
        var handler = new SavingsRateHandler(_ => Response(months));
        await using var context = CreateContext(handler);
        var card = await RenderAndStartRefresh(context);

        _snapshots.Verify(x => x.SetAsync(_key, It.Is<SavingsRateCardSnapshot>(snapshot =>
            snapshot.Model!.Months[snapshot.Model.Months.Count - 1].Spending == 30m)), Times.Once);
    }

    [Fact]
    public async Task FailedMonthPreservesPaintedSnapshotAndDoesNotWritePartialValues()
    {
        Stored(25m);
        var handler = new SavingsRateHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await using var context = CreateContext(handler);
        var card = await RenderAndStartRefresh(context);

        Assert.Equal(1, handler.Count);
        Assert.Equal("25.00", Spent(card));
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<SavingsRateCardSnapshot>()), Times.Never);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("currency")]
    [InlineData("horizon")]
    [InlineData("as-of-month")]
    [InlineData("null-month")]
    [InlineData("schema")]
    public async Task InvalidSnapshotScopeOrMonth_IsNotPainted(string invalidField)
    {
        var snapshot = SnapshotForMonth(new DateOnly(2026, 7, 1), 99m);
        switch (invalidField)
        {
            case "user": snapshot.UserId = 2; break;
            case "currency": snapshot.CurrencyId = 2; break;
            case "horizon": snapshot.HorizonMonths = 11; break;
            case "as-of-month": snapshot.AsOfMonth = new DateOnly(2026, 6, 1); break;
            case "null-month":
                var months = snapshot.Model!.Months.ToArray();
                months[0] = null!;
                snapshot.Model = new SavingsRateCardModel(months);
                break;
            case "schema": snapshot.SchemaVersion++; break;
        }
        _snapshots.Setup(x => x.GetAsync<SavingsRateCardSnapshot>(_key)).ReturnsAsync(snapshot);
        var handler = new SavingsRateHandler(_ => Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 30m, 0m)), defer: true);
        await using var context = CreateContext(handler);
        var card = Render(context);
        Authenticate(context);
        card.Instance.AsOfDate = _asOf;
        var refresh = card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());
        await handler.WaitForPendingAsync(1);
        Assert.Equal(1, handler.PendingCount);

        Assert.Empty(Splits(card));
        handler.CompleteAll();
        await refresh;

        Assert.Equal("30.00", Spent(card));
    }

    [Fact]
    public async Task SameScopeSnapshotReadFailureAndFreshFailureRetainsMountedValues()
    {
        var handler = new SavingsRateHandler((_, index) => index == 0
            ? Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 25m, 0m))
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await using var context = CreateContext(handler);
        var card = await RenderAndStartRefresh(context);
        _snapshots.SetupSequence(x => x.GetAsync<SavingsRateCardSnapshot>(_key))
            .ReturnsAsync((SavingsRateCardSnapshot?)null)
            .ThrowsAsync(new InvalidOperationException("storage unavailable"));

        await card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());

        Assert.Equal("25.00", Spent(card));
        Assert.DoesNotContain("This card did not load.", card.Markup);
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<SavingsRateCardSnapshot>()), Times.Once);
    }

    [Fact]
    public async Task NewUserSettingsFailure_ClearsPreviouslyMountedUserData()
    {
        var handler = new SavingsRateHandler(_ => Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 25m, 0m)));
        await using var context = CreateContext(handler);
        var card = await RenderAndStartRefresh(context);
        Mock.Get(context.Services.GetRequiredService<ILoginService>())
            .Setup(x => x.GetLoggedUser())
            .ReturnsAsync(new UserSession { UserId = 2, UserName = "other", Password = "", UserRole = UserRole.User });
        Mock.Get(context.Services.GetRequiredService<ISettingsService>())
            .Setup(x => x.GetCurrencyAsync())
            .ThrowsAsync(new InvalidOperationException("settings unavailable"));

        await card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());

        Assert.Empty(Splits(card));
        Assert.Contains("This card did not load.", card.Markup);
    }

    [Fact]
    public async Task CurrencyChange_ClearsOldViewBeforeSnapshotReadCompletes()
    {
        var handler = new SavingsRateHandler((_, index) => index == 0
            ? Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 25m, 0m))
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await using var context = CreateContext(handler);
        var card = await RenderAndStartRefresh(context);
        var usdKey = $"savings-rate-card:v2:1:{DefaultCurrency.USD.Id}:12";
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource<SavingsRateCardSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _snapshots.Setup(x => x.GetAsync<SavingsRateCardSnapshot>(usdKey))
            .Returns(async () =>
            {
                readStarted.TrySetResult();
                return await releaseRead.Task;
            });
        Mock.Get(context.Services.GetRequiredService<ISettingsService>())
            .Setup(x => x.GetCurrencyAsync())
            .ReturnsAsync(DefaultCurrency.USD);
        var refresh = card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());
        await readStarted.Task;

        Assert.Empty(Splits(card));
        releaseRead.SetResult(null);
        await refresh;

        Assert.Empty(Splits(card));
        Assert.Contains("This card did not load.", card.Markup);
    }

    [Fact]
    public async Task SnapshotWriteFailure_LeavesFreshValuesVisible()
    {
        var handler = new SavingsRateHandler(_ => Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 30m, 0m)));
        await using var context = CreateContext(handler);
        _snapshots.Setup(x => x.SetAsync(_key, It.IsAny<SavingsRateCardSnapshot>()))
            .ThrowsAsync(new InvalidOperationException("storage unavailable"));
        var card = await RenderAndStartRefresh(context);

        Assert.Equal("30.00", Spent(card));
        Assert.DoesNotContain("This card did not load.", card.Markup);
        _snapshots.Verify(x => x.SetAsync(_key, It.IsAny<SavingsRateCardSnapshot>()), Times.Once);
    }

    [Fact]
    public async Task SupersededMonthBatch_CannotPaintOrWriteAfterNewerBatch()
    {
        var handler = new SavingsRateHandler((_, index) => Response(UniformMonths(
            new DateOnly(2025, 8, 1), 100m, index == 0 ? 25m : 40m, 0m)), defer: true);
        await using var context = CreateContext(handler);
        var card = Render(context);
        Authenticate(context);
        card.Instance.AsOfDate = _asOf;
        var olderRefresh = card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());
        await handler.WaitForPendingAsync(1);
        Assert.Equal(1, handler.PendingCount);
        var newerRefresh = card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());
        await handler.WaitForPendingAsync(2);
        Assert.Equal(2, handler.PendingCount);
        Assert.True(handler.Tokens[0].IsCancellationRequested);

        handler.CompleteRange(1, 2);
        await newerRefresh;
        Assert.Equal("40.00", Spent(card));
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<SavingsRateCardSnapshot>()), Times.Once);

        handler.CompleteRange(0, 1);
        await olderRefresh;

        Assert.Equal("40.00", Spent(card));
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<SavingsRateCardSnapshot>()), Times.Once);
    }

    [Fact]
    public async Task NullBodyIsFailureRatherThanAnEmptyMonth()
    {
        var handler = new SavingsRateHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", System.Text.Encoding.UTF8, "application/json") });
        await using var context = CreateContext(handler);
        var card = await RenderAndStartRefresh(context);

        Assert.Contains("This card did not load.", card.Markup);
        Assert.Empty(Splits(card));
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<SavingsRateCardSnapshot>()), Times.Never);
    }

    [Fact]
    public async Task DisposeDuringRefresh_CancelsRequestAndPreventsLatePaintAndSnapshotWrite()
    {
        var handler = new SavingsRateHandler(_ => Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 25m, 0m)), defer: true);
        await using var context = CreateContext(handler);
        var card = Render(context);
        Authenticate(context);
        card.Instance.AsOfDate = _asOf;
        var refresh = card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());
        await handler.WaitForPendingAsync(1);
        Assert.Equal(1, handler.PendingCount);

        // Called off a busy dispatcher, bUnit forgets the components before it detaches them, so nothing is disposed.
        await context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);
        Assert.True(handler.Tokens[0].IsCancellationRequested);
        handler.CompleteAll();
        await refresh;

        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<SavingsRateCardSnapshot>()), Times.Never);
    }

    [Fact]
    public async Task SplitsTheSalaryOfTheMonthAndOfTheYear()
    {
        var card = await RenderMonths(Enumerable.Repeat(Month(1000m, 600m, 250m), 11).Append(Month(1000m, 726m, 256m)));

        Assert.Contains("What you keep", card.Find("h2").TextContent);
        Assert.Equal(["July so far", "Last 12 months"], Periods(card));
        Assert.Equal(["27.4% kept", "39.0% kept"], Rates(card));
        Assert.Equal(["Spent 726.00", "Invested 256.00", "Left 18.00"], Figures(card, 0));
        Assert.Equal(["Spent 7,326.00", "Invested 3,006.00", "Left 1,668.00"], Figures(card, 1));
        Assert.Equal(["flex:72.6 1 0", "flex:25.6 1 0", "flex:1.8 1 0"], BarParts(card, 0));
    }

    [Fact]
    public async Task FewerMonthsThanTheYear_NamesTheMonthsSinceTheFirstSalary()
    {
        // Spending before the first salary, and in a month without one, is not taken from the salary of the others.
        var card = await RenderMonths([Month(0m, 900m, 0m), Month(1000m, 500m, 100m), Month(0m, 300m, 50m), Month(1000m, 700m, 100m)]);

        Assert.Equal(["July so far", "Last 3 months"], Periods(card));
        Assert.Equal(["Spent 1,200.00", "Invested 200.00", "Left 600.00"], Figures(card, 1));
    }

    [Fact]
    public async Task FirstSalaryThisMonth_ShowsOnlyThisMonth()
    {
        var card = await RenderMonths([Month(0m, 900m, 0m), Month(1000m, 500m, 100m)]);

        Assert.Equal(["July so far"], Periods(card));
    }

    [Fact]
    public async Task NoSalaryThisMonth_KeepsTheFiguresWithoutRateOrLeft()
    {
        var card = await RenderMonths([Month(1000m, 500m, 100m), Month(0m, 300m, 50m)]);

        Assert.Equal(["No salary yet", "50.0% kept"], Rates(card));
        Assert.Equal(["Spent 300.00", "Invested 50.00"], Figures(card, 0));
        Assert.Empty(BarParts(card, 0));
        Assert.Equal(["Spent 500.00", "Invested 100.00", "Left 400.00"], Figures(card, 1));
    }

    [Theory]
    [InlineData(800, 300, "20.0% kept", "100.00", new[] { "flex:80 1 0", "flex:20 1 0", "flex:10 1 0" })]
    [InlineData(1200, 300, "-20.0% kept", "500.00", new[] { "flex:100 1 0", "flex:50 1 0" })]
    public async Task MoreThanTheSalary_ShowsWhatCameFromSavings(int spent, int invested, string rate, string fromSavings, string[] bar)
    {
        var card = await RenderMonths([Month(1000m, spent, invested)]);

        Assert.Equal([rate], Rates(card));
        Assert.Equal($"From savings {fromSavings}", Figures(card, 0)[2]);
        Assert.Equal(bar, BarParts(card, 0));
    }

    [Fact]
    public async Task ExactlyTheSalary_LeavesZeroWithoutABarPart()
    {
        var card = await RenderMonths([Month(1000m, 700m, 300m)]);

        Assert.Equal("Left 0.00", Figures(card, 0)[2]);
        Assert.Equal(2, BarParts(card, 0).Length);
    }

    [Fact]
    public async Task ConvertedAmounts_AreRoundedSoThePartsAddUp()
    {
        var card = await RenderMonths([Month(100.004m, 50.005m, 49.995m)]);

        Assert.Equal(["Spent 50.01", "Invested 50.00", "From savings 0.01"], Figures(card, 0));
    }

    [Fact]
    public async Task NoSalaryInTheYear_ReplacesTheSnapshotAndPointsToTheLabel()
    {
        Stored(25m);
        await using var context = CreateContext(new SavingsRateHandler(_ => Response([])));
        var card = await RenderAndStartRefresh(context);

        Assert.Empty(Splits(card));
        Assert.Contains("No salary found yet", card.Markup);
        Assert.Equal("Transactions", card.Find("a").GetAttribute("href"));
        _snapshots.Verify(x => x.SetAsync(_key, It.Is<SavingsRateCardSnapshot>(snapshot =>
            snapshot.Model!.Months.All(month => month.Salary == 0m && month.Spending == 0m && month.Invested == 0m))), Times.Once);
    }

    [Fact]
    public async Task SnapshotSavedWithoutInvested_IsNotPainted()
    {
        _snapshots.Setup(x => x.GetAsync<SavingsRateCardSnapshot>($"savings-rate-card:1:{DefaultCurrency.PLN.Id}:12"))
            .ReturnsAsync(SnapshotForMonth(new DateOnly(2026, 7, 1), 25m));
        await using var context = CreateContext(new SavingsRateHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var card = await RenderAndStartRefresh(context);

        Assert.Empty(Splits(card));
    }

    [Fact]
    public async Task FailedLoad_CanBeTriedAgain()
    {
        await using var context = CreateContext(new SavingsRateHandler((_, index) => index == 0
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Response(UniformMonths(new DateOnly(2025, 8, 1), 100m, 25m, 0m))));
        var card = await RenderAndStartRefresh(context);
        Assert.Contains("This card did not load.", card.Markup);

        await card.Find(".keep-message button").ClickAsync(new());

        card.WaitForState(() => Splits(card).Count == 2, TimeSpan.FromSeconds(30));
        Assert.Equal("25.00", Spent(card));
    }

    private static SavingsRate Month(decimal salary, decimal spending, decimal invested) =>
        new() { Salary = salary, Spending = spending, Invested = invested };

    private static List<SavingsRate> UniformMonths(DateOnly firstMonth, decimal salary, decimal spending, decimal invested) =>
        [.. Enumerable.Range(0, 12).Select(offset =>
        {
            var m = firstMonth.AddMonths(offset);
            return new SavingsRate
            {
                Start = new DateTime(m.Year, m.Month, 1, 0, 0, 0, DateTimeKind.Utc),
                Salary = salary,
                Spending = spending,
                Invested = invested,
            };
        })];

    /// <summary>Renders the card with the given months, the last one being July 2026; earlier months are empty.</summary>
    private async Task<IRenderedComponent<SavingsRateCard>> RenderMonths(IEnumerable<SavingsRate> months)
    {
        SavingsRate[] all = [.. months];
        var firstMonth = new DateOnly(2026, 7, 1).AddMonths(-(all.Length - 1));
        List<SavingsRate> dated = [.. all.Select((rate, index) =>
        {
            var m = firstMonth.AddMonths(index);
            return new SavingsRate
            {
                Start = new DateTime(m.Year, m.Month, 1, 0, 0, 0, DateTimeKind.Utc),
                Salary = rate.Salary,
                Spending = rate.Spending,
                Invested = rate.Invested,
            };
        })];
        var context = CreateContext(new SavingsRateHandler(_ => Response(dated)));
        _contexts.Add(context);
        return await RenderAndStartRefresh(context);
    }

    private static IReadOnlyList<IElement> Splits(IRenderedComponent<SavingsRateCard> card) => [.. card.FindAll(".keep-part").Where(part => part.QuerySelector(".split-figures") is not null)];

    private static bool IsLoaded(IRenderedComponent<SavingsRateCard> card) => card.Find(".keep").GetAttribute("aria-busy") == "false";

    private static string Spent(IRenderedComponent<SavingsRateCard> card) => card.Find(".split-figures dd").TextContent;

    private static string[] Periods(IRenderedComponent<SavingsRateCard> card) => [.. card.FindAll(".split-period").Select(x => x.TextContent)];

    private static string[] Rates(IRenderedComponent<SavingsRateCard> card) => [.. card.FindAll(".split-rate").Select(x => x.TextContent.Trim())];

    private static string[] Figures(IRenderedComponent<SavingsRateCard> card, int split) =>
        [.. Splits(card)[split].QuerySelectorAll(".split-figures > div").Select(x => $"{x.QuerySelector("dt")!.TextContent} {x.QuerySelector("dd")!.TextContent}")];

    private static string[] BarParts(IRenderedComponent<SavingsRateCard> card, int split) =>
        [.. Splits(card)[split].QuerySelectorAll(".split-bar-part").Select(x => x.GetAttribute("style")!.Split(';')[0])];

    private void Stored(decimal spending)
    {
        StoredForMonth(spending, new DateOnly(2026, 7, 1));
    }

    private void StoredForMonth(decimal spending, DateOnly asOfMonth)
    {
        _snapshots.Setup(x => x.GetAsync<SavingsRateCardSnapshot>(_key)).ReturnsAsync(SnapshotForMonth(asOfMonth, spending));
    }

    private static SavingsRateCardSnapshot SnapshotForMonth(DateOnly asOfMonth, decimal spending)
    {
        var firstMonth = asOfMonth.AddMonths(-11);
        var model = new SavingsRateCardModel(Enumerable.Range(0, 12)
            .Select(index => new SavingsRateMonthModel(firstMonth.AddMonths(index), 100m, spending, 0m)).ToArray());
        return new SavingsRateCardSnapshot
        {
            SchemaVersion = FinanceManager.Components.Shared.Models.SnapshotBase.CurrentSchemaVersion,
            UserId = 1,
            CurrencyId = DefaultCurrency.PLN.Id,
            HorizonMonths = 12,
            AsOfMonth = asOfMonth,
            AsOfDateTime = new DateTime(asOfMonth.Year, asOfMonth.Month, 1, 0, 0, 0, DateTimeKind.Unspecified),
            Model = model,
        };
    }

    private async Task<IRenderedComponent<SavingsRateCard>> RenderAndStartRefresh(BunitContext context)
    {
        var card = Render(context);
        Authenticate(context);
        card.Instance.AsOfDate = _asOf;
        await card.InvokeAsync(() => card.Instance.LoadSavingsRatesAsync());
        Assert.Equal(1, context.Services.GetRequiredService<SavingsRateHandler>().Count);
        return card;
    }

    private BunitContext CreateContext(SavingsRateHandler handler)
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

    private static IRenderedComponent<SavingsRateCard> Render(BunitContext context)
    {
        var login = Mock.Get(context.Services.GetRequiredService<ILoginService>());
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync((UserSession?)null);
        return context.Render<SavingsRateCard>();
    }

    private static IRenderedComponent<SavingsRateCard> RenderAuthenticated(BunitContext context) =>
        context.Render<SavingsRateCard>();

    private static void Authenticate(BunitContext context) =>
        Mock.Get(context.Services.GetRequiredService<ILoginService>())
            .Setup(x => x.GetLoggedUser())
            .ReturnsAsync(() => new UserSession { UserId = 1, UserName = "tester", Password = "", UserRole = UserRole.User });

    private static HttpResponseMessage Response(List<SavingsRate> rates) => new(HttpStatusCode.OK) { Content = JsonContent.Create(rates) };

    private static DateTime ParseStart(HttpRequestMessage request)
    {
        var encoded = request.RequestUri!.Query.Split('&').Single(part => part.StartsWith("start=", StringComparison.Ordinal))[6..];
        return DateTime.Parse(Uri.UnescapeDataString(encoded), null, System.Globalization.DateTimeStyles.RoundtripKind);
    }

    private sealed class SavingsRateHandler(
        Func<HttpRequestMessage, int, HttpResponseMessage> response,
        bool defer = false) : HttpMessageHandler
    {
        private readonly List<(TaskCompletionSource<HttpResponseMessage> Completion, HttpResponseMessage Response)> _pending = [];
        private readonly List<(int Count, TaskCompletionSource Signal)> _waiters = [];
        private readonly object _sync = new();
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public int PendingCount { get { lock (_sync) return _pending.Count; } }
        public List<DateTime> StartDates { get; } = [];
        public List<DateTime> EndDates { get; } = [];
        public List<string> RequestPaths { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];

        public SavingsRateHandler(Func<HttpRequestMessage, HttpResponseMessage> response, bool defer = false)
            : this((request, _) => response(request), defer) { }

        // WaitForAssertion only re-checks after a render, and queuing a request does not render.
        public Task WaitForPendingAsync(int count)
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                if (_pending.Count >= count) signal.SetResult();
                else _waiters.Add((count, signal));
            }
            return signal.Task.WaitAsync(TimeSpan.FromSeconds(30), Xunit.TestContext.Current.CancellationToken);
        }

        public void CompleteAll()
            => CompleteRange(0, Count);

        public void CompleteRange(int startIndex, int endIndex)
        {
            lock (_sync)
                foreach (var pending in _pending.Skip(startIndex).Take(endIndex - startIndex))
                    pending.Completion.TrySetResult(pending.Response);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = Interlocked.Increment(ref _count) - 1;
            var responseMessage = response(request, index);
            var end = request.RequestUri!.Query.Split('&').Single(part => part.StartsWith("end=", StringComparison.Ordinal))[4..];
            lock (_sync)
            {
                StartDates.Add(ParseStart(request));
                EndDates.Add(DateTime.Parse(Uri.UnescapeDataString(end), null, System.Globalization.DateTimeStyles.RoundtripKind));
                RequestPaths.Add(request.RequestUri!.AbsolutePath);
                Tokens.Add(cancellationToken);
            }
            if (!defer) return Task.FromResult(responseMessage);

            var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                _pending.Add((completion, responseMessage));
                foreach (var waiter in _waiters.Where(waiter => _pending.Count >= waiter.Count))
                    waiter.Signal.TrySetResult();
            }
            return completion.Task;
        }
    }
}
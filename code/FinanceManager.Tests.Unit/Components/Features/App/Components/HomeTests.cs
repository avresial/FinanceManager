using Blazored.LocalStorage;
using Bunit;
using Bunit.TestDoubles;
using FinanceManager.Components.Features.App.Components;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using DashboardComponent = FinanceManager.Components.Features.Dashboard.Components.Dashboard;

namespace FinanceManager.Tests.Unit.Components.Features.App.Components;

[Trait("Category", "Unit")]
public class HomeTests
{
    [Fact]
    public async Task GuestWithTransactions_OpensTheDashboard()
    {
        var backend = new TransactionPresenceTestBackend(transactionCount: 1);
        await using var context = CreateContext(backend, userId: -5);

        var cut = context.Render<Home>();

        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<Stub<DashboardComponent>>()));
        Assert.Empty(cut.FindComponents<Stub<WelcomePage>>());
        Assert.Equal("api/TransactionLog/Exists/-5", Assert.Single(backend.Requests, path => path.StartsWith("api/TransactionLog/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task UserWithNoTransactions_OpensTheWelcomePage()
    {
        await using var context = CreateContext(new TransactionPresenceTestBackend(transactionCount: 0), userId: 3);

        var cut = context.Render<Home>();

        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<Stub<WelcomePage>>()));
        Assert.Empty(cut.FindComponents<Stub<DashboardComponent>>());
    }

    // The cached answer paints at once; the refreshed one, here after a deletion on another device, counts from the next visit.
    [Fact]
    public async Task CachedHasTransactions_OpensTheDashboard_AndIsRefreshedForTheNextVisit()
    {
        var backend = new TransactionPresenceTestBackend(transactionCount: 0);
        CacheSnapshot(backend, new TransactionPresenceSnapshot { UserId = 3, FetchedAtUtc = DateTime.UtcNow, HasTransactions = true });
        // The background refresh renders nothing, so WaitForAssertion would never check again; the write itself is awaited.
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Storage.Setup(x => x.SetItemAsync("nav-menu-cache-v2:3", It.IsAny<TransactionPresenceSnapshot>(), It.IsAny<CancellationToken>()))
            .Callback(() => written.TrySetResult());
        await using var context = CreateContext(backend, userId: 3);

        var cut = context.Render<Home>();

        await written.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        backend.Storage.Verify(x => x.SetItemAsync("nav-menu-cache-v2:3",
            It.Is<TransactionPresenceSnapshot>(snapshot => !snapshot.HasTransactions), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Single(cut.FindComponents<Stub<DashboardComponent>>());
        Assert.Empty(cut.FindComponents<Stub<WelcomePage>>());

        var nextVisit = context.Render<Home>();
        nextVisit.WaitForAssertion(() => Assert.Single(nextVisit.FindComponents<Stub<WelcomePage>>()));
    }

    [Fact]
    public async Task CachedHasTransactions_KeepsTheDashboardWhenTheRefreshFails()
    {
        var backend = new TransactionPresenceTestBackend(failTransactions: true);
        CacheSnapshot(backend, new TransactionPresenceSnapshot { UserId = 3, FetchedAtUtc = DateTime.UtcNow, HasTransactions = true });
        await using var context = CreateContext(backend, userId: 3);

        for (var visit = 1; visit <= 2; visit++)
        {
            var cut = context.Render<Home>();
            // A request renders nothing, so WaitForAssertion would never check again.
            SpinWait.SpinUntil(() => backend.TransactionRequests == visit, TimeSpan.FromSeconds(5));
            Assert.Equal(visit, backend.TransactionRequests);
            Assert.Single(cut.FindComponents<Stub<DashboardComponent>>());
            Assert.DoesNotContain("Could not load your data", cut.Markup);
        }
    }

    [Fact]
    public async Task CachedNoTransactions_IsCheckedAgain_SoTheFirstAddShowsTheDashboard()
    {
        var backend = new TransactionPresenceTestBackend(transactionCount: 1);
        CacheSnapshot(backend, new TransactionPresenceSnapshot { UserId = 3, FetchedAtUtc = DateTime.UtcNow, HasTransactions = false });
        await using var context = CreateContext(backend, userId: 3);

        var cut = context.Render<Home>();

        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<Stub<DashboardComponent>>()));
        Assert.Equal(1, backend.TransactionRequests);
    }

    [Fact]
    public async Task FailedCheck_ShowsARetryAlertThatReloads()
    {
        var backend = new TransactionPresenceTestBackend(failTransactions: true);
        await using var context = CreateContext(backend, userId: 3);

        var cut = context.Render<Home>();

        cut.WaitForAssertion(() => Assert.Contains("Could not load your data", cut.Markup));
        Assert.Empty(cut.FindComponents<Stub<DashboardComponent>>());
        Assert.Empty(cut.FindComponents<Stub<WelcomePage>>());
        Assert.Equal(1, backend.TransactionRequests);

        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, backend.TransactionRequests));
    }

    private static void CacheSnapshot(TransactionPresenceTestBackend backend, TransactionPresenceSnapshot snapshot) =>
        backend.Storage.Setup(x => x.GetItemAsync<TransactionPresenceSnapshot>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<TransactionPresenceSnapshot?>(snapshot));

    private static BunitContext CreateContext(TransactionPresenceTestBackend backend, int userId)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.ComponentFactories.AddStub<DashboardComponent>();
        context.ComponentFactories.AddStub<WelcomePage>();

        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = userId, UserName = userId < 0 ? "guest" : "user", Password = string.Empty, UserRole = UserRole.User, Token = "t" });
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(backend.CreateService());
        context.Services.AddLogging();
        return context;
    }
}
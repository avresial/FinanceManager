using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Services;

[Trait("Category", "Unit")]
public class DashboardCardVisibilityServiceTests
{
    private const string _expectedKey = "dashboard-card-visibility:7";
    private static readonly string[] _defaultOrder = ["a", "b", "c"];
    private static readonly DashboardGridCard[] _cards =
        [.. _defaultOrder.Select(id => new DashboardGridCard(id, id, new(4, 6), DashboardCardWidths.ThirdOrHalf, DashboardCardPreview.List))];

    private static Mock<ILoginService> LoggedInAs(int userId)
    {
        var loginService = new Mock<ILoginService>();
        loginService.Setup(s => s.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = userId,
            UserName = "tester",
            Password = "password",
            UserRole = UserRole.User,
        });
        return loginService;
    }

    [Fact]
    public async Task EnsureLoadedAsync_HydratesHiddenCardsFromSnapshot()
    {
        var snapshotService = new Mock<ISnapshotService>();
        snapshotService
            .Setup(s => s.GetAsync<DashboardCardVisibilitySnapshot>(_expectedKey))
            .ReturnsAsync(new DashboardCardVisibilitySnapshot { HiddenCardIds = [DashboardCards.Liabilities] });

        var service = new DashboardCardVisibilityService(snapshotService.Object, LoggedInAs(7).Object,
            NullLogger<DashboardCardVisibilityService>.Instance);

        await service.EnsureLoadedAsync();

        Assert.True(service.IsHidden(DashboardCards.Liabilities));
        Assert.False(service.IsHidden(DashboardCards.Assets));
    }

    [Fact]
    public async Task EnsureLoadedAsync_WithNoSnapshot_TreatsAllCardsAsVisible()
    {
        var snapshotService = new Mock<ISnapshotService>();
        snapshotService
            .Setup(s => s.GetAsync<DashboardCardVisibilitySnapshot>(It.IsAny<string>()))
            .ReturnsAsync((DashboardCardVisibilitySnapshot?)null);

        var service = new DashboardCardVisibilityService(snapshotService.Object, LoggedInAs(7).Object,
            NullLogger<DashboardCardVisibilityService>.Instance);

        await service.EnsureLoadedAsync();

        Assert.False(service.IsHidden(DashboardCards.Liabilities));
    }

    [Fact]
    public async Task SetHiddenAsync_HidingCard_PersistsUnderPerUserKey()
    {
        var snapshotService = new Mock<ISnapshotService>();
        snapshotService
            .Setup(s => s.GetAsync<DashboardCardVisibilitySnapshot>(It.IsAny<string>()))
            .ReturnsAsync((DashboardCardVisibilitySnapshot?)null);

        var service = new DashboardCardVisibilityService(snapshotService.Object, LoggedInAs(7).Object,
            NullLogger<DashboardCardVisibilityService>.Instance);

        await service.SetHiddenAsync(DashboardCards.Liabilities, true);

        Assert.True(service.IsHidden(DashboardCards.Liabilities));
        snapshotService.Verify(s => s.SetAsync(_expectedKey,
            It.Is<DashboardCardVisibilitySnapshot>(x => x.HiddenCardIds.Contains(DashboardCards.Liabilities))), Times.Once);
    }

    [Fact]
    public async Task SetHiddenAsync_ShowingPreviouslyHiddenCard_RemovesIt()
    {
        var snapshotService = new Mock<ISnapshotService>();
        snapshotService
            .Setup(s => s.GetAsync<DashboardCardVisibilitySnapshot>(It.IsAny<string>()))
            .ReturnsAsync(new DashboardCardVisibilitySnapshot { HiddenCardIds = [DashboardCards.Liabilities] });

        var service = new DashboardCardVisibilityService(snapshotService.Object, LoggedInAs(7).Object,
            NullLogger<DashboardCardVisibilityService>.Instance);

        await service.SetHiddenAsync(DashboardCards.Liabilities, false);

        Assert.False(service.IsHidden(DashboardCards.Liabilities));
        snapshotService.Verify(s => s.SetAsync(_expectedKey,
            It.Is<DashboardCardVisibilitySnapshot>(x => !x.HiddenCardIds.Contains(DashboardCards.Liabilities))), Times.Once);
    }

    [Fact]
    public async Task SetHiddenAsync_WhenStateUnchanged_DoesNotPersistAgain()
    {
        var snapshotService = new Mock<ISnapshotService>();
        snapshotService
            .Setup(s => s.GetAsync<DashboardCardVisibilitySnapshot>(It.IsAny<string>()))
            .ReturnsAsync((DashboardCardVisibilitySnapshot?)null);

        var service = new DashboardCardVisibilityService(snapshotService.Object, LoggedInAs(7).Object,
            NullLogger<DashboardCardVisibilityService>.Instance);

        // Card is already visible; asking to show it again is a no-op.
        await service.SetHiddenAsync(DashboardCards.Liabilities, false);

        snapshotService.Verify(s => s.SetAsync(It.IsAny<string>(), It.IsAny<DashboardCardVisibilitySnapshot>()), Times.Never);
    }
    [Fact]
    public async Task PagePreferences_AreIndependentAndSurviveReload()
    {
        var stored = new Dictionary<string, DashboardCardVisibilitySnapshot>();
        var snapshots = new Mock<ISnapshotService>();
        snapshots.Setup(s => s.GetAsync<DashboardCardVisibilitySnapshot>(It.IsAny<string>()))
            .ReturnsAsync((string key) => stored.GetValueOrDefault(key));
        snapshots.Setup(s => s.SetAsync(It.IsAny<string>(), It.IsAny<DashboardCardVisibilitySnapshot>()))
            .Callback<string, DashboardCardVisibilitySnapshot>((key, value) => stored[key] = value)
            .Returns(Task.CompletedTask);
        var login = LoggedInAs(7).Object;
        var service = new DashboardCardVisibilityService(snapshots.Object, login,
            NullLogger<DashboardCardVisibilityService>.Instance);

        await service.SetHiddenAsync("distribution", true, "assets");
        await service.SetHiddenAsync(DashboardCards.Liabilities, true);
        await service.EnsureLoadedAsync("liabilities");
        Assert.False(service.IsHidden("distribution", "liabilities"));
        Assert.False(service.IsHidden("distribution"));
        Assert.True(stored.ContainsKey("dashboard-card-visibility:assets:7"));
        Assert.True(stored.ContainsKey(_expectedKey));

        var reloaded = new DashboardCardVisibilityService(snapshots.Object, login,
            NullLogger<DashboardCardVisibilityService>.Instance);
        await reloaded.EnsureLoadedAsync("assets");
        await reloaded.EnsureLoadedAsync();
        await reloaded.SetHiddenAsync("distribution", false, "liabilities");
        Assert.All(new[] { "investments-value", "holdings", "dividends" }, id => Assert.False(reloaded.IsHidden(id, "assets")));
        Assert.True(reloaded.IsHidden("distribution", "assets"));
        Assert.True(reloaded.IsHidden(DashboardCards.Liabilities));
        Assert.False(reloaded.IsHidden("distribution", "liabilities"));
    }

    [Theory]
    [InlineData("assets")]
    [InlineData("liabilities")]
    public async Task PagePreferences_LoadOncePerPage(string page)
    {
        var snapshots = new Mock<ISnapshotService>();
        var service = new DashboardCardVisibilityService(snapshots.Object, LoggedInAs(7).Object,
            NullLogger<DashboardCardVisibilityService>.Instance);
        await service.EnsureLoadedAsync(page);
        await service.EnsureLoadedAsync(page);
        snapshots.Verify(s => s.GetAsync<DashboardCardVisibilitySnapshot>($"dashboard-card-visibility:{page}:7"), Times.Once);
    }

    [Fact]
    public async Task MoveAsync_PersistsWholeOrderPerPageAndKeepsHiddenCards()
    {
        var snapshots = new JsonSnapshotService();
        var service = CreateService(snapshots);
        await service.SetHiddenAsync("b", true, "assets");

        await service.MoveAsync("c", "a", _defaultOrder, "assets");

        Assert.Equal(["c", "a", "b"], service.GetOrder(_defaultOrder, "assets"));
        Assert.Equal(_defaultOrder, service.GetOrder(_defaultOrder, "liabilities"));
        var reloaded = CreateService(snapshots);
        await reloaded.EnsureLoadedAsync("assets");
        Assert.Equal(["c", "a", "b"], reloaded.GetOrder(_defaultOrder, "assets"));
        Assert.True(reloaded.IsHidden("b", "assets"));
    }

    [Fact]
    public async Task SetHiddenAsync_KeepsTheCardsPlaceInTheOrder()
    {
        var snapshots = new JsonSnapshotService();
        var service = CreateService(snapshots);
        await service.MoveAsync("c", "a", _defaultOrder, "assets");

        await service.SetHiddenAsync("c", true, "assets");
        await service.SetHiddenAsync("c", false, "assets");

        var reloaded = CreateService(snapshots);
        await reloaded.EnsureLoadedAsync("assets");
        Assert.Equal(["c", "a", "b"], reloaded.GetOrder(_defaultOrder, "assets"));
    }

    [Fact]
    public async Task MoveAsync_ToOwnPlace_DoesNotPersist()
    {
        var snapshots = new JsonSnapshotService();

        await CreateService(snapshots).MoveAsync("a", "a", _defaultOrder, "assets");

        Assert.Equal(0, snapshots.WriteCount);
    }

    [Fact]
    public async Task ResetAsync_ShowsEveryCardInDefaultOrder()
    {
        var snapshots = new JsonSnapshotService();
        var service = CreateService(snapshots);
        Assert.True(service.IsDefault(_cards, "assets"));
        await service.SetHiddenAsync("b", true, "assets");
        await service.MoveAsync("c", "a", _defaultOrder, "assets");
        Assert.False(service.IsDefault(_cards, "assets"));

        await service.ResetAsync("assets");

        Assert.True(service.IsDefault(_cards, "assets"));
        var reloaded = CreateService(snapshots);
        await reloaded.EnsureLoadedAsync("assets");
        Assert.True(reloaded.IsDefault(_cards, "assets"));
    }

    [Fact]
    public void SnapshotSavedBeforeCardsCouldBeMoved_KeepsHiddenCardsAndHasNoOrder()
    {
        var snapshot = JsonSerializer.Deserialize<DashboardCardVisibilitySnapshot>("""{"HiddenCardIds":["b"],"SchemaVersion":1}""");

        Assert.NotNull(snapshot);
        Assert.Equal(["b"], snapshot.HiddenCardIds);
        Assert.Empty(snapshot.CardOrder);
    }

    [Fact]
    public async Task SetWidthAsync_PersistsPerPageAndSurvivesHidingAndReload()
    {
        var snapshots = new JsonSnapshotService();
        var service = CreateService(snapshots);

        await service.SetWidthAsync("b", DashboardCardWidth.Third, "assets");
        await service.SetHiddenAsync("b", true, "assets");
        await service.SetHiddenAsync("b", false, "assets");
        await service.MoveAsync("c", "a", _defaultOrder, "assets");

        var reloaded = CreateService(snapshots);
        await reloaded.EnsureLoadedAsync("assets");
        await reloaded.EnsureLoadedAsync("liabilities");
        Assert.Equal(DashboardCardWidth.Third, reloaded.GetWidth(_cards[1], "assets"));
        Assert.Null(reloaded.GetWidth(_cards[0], "assets"));
        Assert.Null(reloaded.GetWidth(_cards[1], "liabilities"));
        Assert.Equal(["c", "a", "b"], reloaded.GetOrder(_defaultOrder, "assets"));
    }

    [Fact]
    public async Task SetWidthAsync_ToAuto_ForgetsTheWidth_AndSkipsUnchangedSaves()
    {
        var snapshots = new JsonSnapshotService();
        var service = CreateService(snapshots);
        await service.SetWidthAsync("a", null, "assets");
        Assert.Equal(0, snapshots.WriteCount);
        await service.SetWidthAsync("a", DashboardCardWidth.Half, "assets");
        await service.SetWidthAsync("a", DashboardCardWidth.Half, "assets");
        Assert.Equal(1, snapshots.WriteCount);

        await service.SetWidthAsync("a", null, "assets");

        var reloaded = CreateService(snapshots);
        await reloaded.EnsureLoadedAsync("assets");
        Assert.Null(reloaded.GetWidth(_cards[0], "assets"));
        Assert.True(reloaded.IsDefault(_cards, "assets"));
    }

    [Theory]
    [InlineData(DashboardCardWidth.Full)]
    [InlineData((DashboardCardWidth)5)]
    public async Task GetWidth_ThatTheCardDoesNotOffer_IsAuto(DashboardCardWidth saved)
    {
        var snapshots = new JsonSnapshotService();
        await CreateService(snapshots).SetWidthAsync("a", saved, "assets");

        var service = CreateService(snapshots);
        await service.EnsureLoadedAsync("assets");

        Assert.Null(service.GetWidth(_cards[0], "assets"));
        Assert.True(service.IsDefault(_cards, "assets"));
    }

    [Fact]
    public async Task ResetAsync_PutsWidthsBackToAuto()
    {
        var snapshots = new JsonSnapshotService();
        var service = CreateService(snapshots);
        await service.SetWidthAsync("a", DashboardCardWidth.Third, "assets");
        Assert.False(service.IsDefault(_cards, "assets"));

        await service.ResetAsync("assets");

        var reloaded = CreateService(snapshots);
        await reloaded.EnsureLoadedAsync("assets");
        Assert.True(service.IsDefault(_cards, "assets"));
        Assert.Null(reloaded.GetWidth(_cards[0], "assets"));
    }

    [Fact]
    public void SnapshotSavedBeforeWidthsCouldBeChosen_KeepsItsChoicesAndHasNoWidths()
    {
        var snapshot = JsonSerializer.Deserialize<DashboardCardVisibilitySnapshot>(
            """{"HiddenCardIds":["b"],"CardOrder":["c","a","b"],"SchemaVersion":1}""");

        Assert.NotNull(snapshot);
        Assert.Equal(["b"], snapshot.HiddenCardIds);
        Assert.Equal(["c", "a", "b"], snapshot.CardOrder);
        Assert.Empty(snapshot.CardWidths);
    }

    private static DashboardCardVisibilityService CreateService(ISnapshotService snapshots) =>
        new(snapshots, LoggedInAs(7).Object, NullLogger<DashboardCardVisibilityService>.Instance);
}
using AngleSharp.Dom;
using Bunit;
using FinanceManager.Application.Alerts.Models;
using FinanceManager.Components.Features.Alerts.Components;
using FinanceManager.Components.Features.Alerts.HttpClients;
using FinanceManager.Components.Features.Alerts.Models;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Alerts;

[Trait("Category", "Unit")]
public sealed class AlertsPageTests
{
    private static readonly Guid _alertId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly ManualTimeProvider _clock = new();
    private StatusMessages _messages = default!;

    [Fact]
    public async Task NoAlerts_OffersANewOneInsteadOfTheList()
    {
        var handler = new AlertsHandler { IsEmpty = true };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Contains("No alerts yet", cut.Markup));
        Assert.Empty(cut.FindAll(".fm-alert-head"));

        await ClickAsync(cut, ".fm-alerts-state button");

        Assert.Equal("New alert", Title(cut));
        Assert.Equal("0", Currency(cut));
        Assert.Contains("alert=new", Address(context));
    }

    [Fact]
    public async Task NothingLoaded_SaysSoAndTriesAgain()
    {
        var handler = new AlertsHandler { EvaluationStatus = HttpStatusCode.ServiceUnavailable };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load your alerts", cut.Markup));
        Assert.DoesNotContain("No alerts yet", cut.Markup);

        handler.EvaluationStatus = HttpStatusCode.OK;
        await ClickAsync(cut, ".fm-alerts-state button");

        cut.WaitForAssertion(() => Assert.Contains("Fresh alert", cut.Markup));
        Assert.DoesNotContain("Couldn’t load your alerts", cut.Markup);
    }

    [Fact]
    public async Task SnapshotHit_PaintsBeforeEvaluationAndKeepsItOnFailure()
    {
        var handler = new AlertsHandler { DelayEvaluation = true };
        var snapshots = new SnapshotStore { Snapshot = Snapshot("Cached alert") };
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<AlertsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Cached alert", cut.Markup));
        Assert.Empty(cut.FindAll(".fm-alert-row--loading"));
        // A request renders nothing, so WaitForAssertion would never check again.
        SpinWait.SpinUntil(() => handler.GetCount == 1 && handler.EvaluateCount == 1, TimeSpan.FromSeconds(5));
        Assert.Equal(1, handler.GetCount);
        Assert.Equal(1, handler.EvaluateCount);

        handler.CompleteEvaluation(HttpStatusCode.ServiceUnavailable);
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t check the alerts. These are the last values.", Message));
        Assert.Contains("Cached alert", cut.Markup);
        Assert.Equal("Cached alert", snapshots.Snapshot!.Alerts[0].Title);
    }

    [Fact]
    public async Task Row_ShowsRuleValueAndStatus()
    {
        await using var context = CreateContext(new AlertsHandler(), new SnapshotStore());
        var cut = Loaded(context);

        cut.WaitForAssertion(() => Assert.Equal("Cash balance > 100.00 PLN", cut.Find(".fm-alert-rule").TextContent));
        Assert.Equal("50.00 PLN", cut.Find(".fm-alert-now").TextContent);
        Assert.Equal("OK", cut.Find(".fm-alert-status").TextContent);
        Assert.Equal("true", Switch(cut).GetAttribute("aria-checked"));
    }

    [Fact]
    public async Task Pick_OpensTheCard_AndClosingLeadsBackToTheList()
    {
        await using var context = CreateContext(new AlertsHandler(), new SnapshotStore());
        var cut = Loaded(context);
        Assert.True(cut.Find("#fm-alerts-card").HasAttribute("inert"));

        await OpenAsync(cut);

        Assert.Equal("Fresh alert", Title(cut));
        Assert.Contains($"alert={_alertId}", Address(context));
        Assert.Equal("true", cut.Find(".fm-alert-open").GetAttribute("aria-expanded"));
        Assert.False(cut.Find("#fm-alerts-card").HasAttribute("inert"));
        Assert.Contains("above 100.00 PLN", cut.Find("dl").TextContent);

        await ClickAsync(cut, ".fm-alerts-close");
        Assert.Single(context.JSInterop.Invocations["history.back"]);
    }

    [Fact]
    public async Task List_IsCentered_UntilTheCardFirstOpens()
    {
        await using var context = CreateContext(new AlertsHandler(), new SnapshotStore());
        var cut = Loaded(context);
        Assert.Contains("fm-content-position--centered", cut.Find(".fm-content-position").ClassName);

        await OpenAsync(cut);
        Assert.DoesNotContain("fm-content-position--centered", cut.Find(".fm-content-position").ClassName);

        await cut.InvokeAsync(() => context.Services.GetRequiredService<NavigationManager>().NavigateTo("Alerts"));
        cut.WaitForAssertion(() => Assert.True(cut.Find("#fm-alerts-card").HasAttribute("inert")));
        Assert.DoesNotContain("fm-content-position--centered", cut.Find(".fm-content-position").ClassName);
    }

    [Fact]
    public async Task AddressOfAnAlertThatDoesNotExist_LeadsToTheList()
    {
        await using var context = CreateContext(new AlertsHandler(), new SnapshotStore());
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"Alerts?alert={Guid.NewGuid()}");
        var cut = Loaded(context);

        cut.WaitForAssertion(() => Assert.EndsWith("/Alerts", Address(context)));
        Assert.True(cut.Find("#fm-alerts-card").HasAttribute("inert"));
    }

    [Fact]
    public async Task ShowAll_LoadsEveryMatchingTransaction_AndSaysWhenItCannot()
    {
        var handler = new AlertsHandler { MatchCount = 7, AllMatchesStatus = HttpStatusCode.ServiceUnavailable };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        Assert.Equal("7 matching transactions", cut.Find("h3").TextContent);
        Assert.Equal(5, cut.FindAll(".fm-alert-body li").Count);

        await ClickAsync(cut, ".fm-alert-more");
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the other transactions", cut.Markup));
        Assert.Equal(5, cut.FindAll(".fm-alert-body li").Count);

        handler.AllMatchesStatus = HttpStatusCode.OK;
        await ClickAsync(cut, ".fm-alert-more");
        cut.WaitForAssertion(() => Assert.Equal(7, cut.FindAll(".fm-alert-body li").Count));
        Assert.Empty(cut.FindAll(".fm-alert-more"));
    }

    [Fact]
    public async Task Form_OffersTheUsersCurrencies_StartingWithThePreferredOne()
    {
        await using var context = CreateContext(new AlertsHandler(), new SnapshotStore());
        var cut = Loaded(context);

        await OpenNewAsync(cut);

        Assert.Equal("0", Currency(cut));
        // EUR exists in the catalog but the user has no EUR transactions.
        Assert.Equal(["PLN", "USD"], CurrencyOptions(cut));
    }

    [Fact]
    public async Task CurrencyOptions_FallBackToTheWholeCatalogWhenTheUsersCurrenciesAreUnknown()
    {
        await using var context = CreateContext(new AlertsHandler(), new SnapshotStore(), ownedCurrencies: HttpStatusCode.ServiceUnavailable);
        var cut = Loaded(context);
        await OpenNewAsync(cut);

        Assert.Equal(["EUR", "PLN", "USD"], CurrencyOptions(cut));
    }

    [Fact]
    public async Task EditingAnAlertInACurrencyWithoutTransactions_StillOffersThatCurrency()
    {
        await using var context = CreateContext(new AlertsHandler { StoredCurrencyId = 1 }, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await EditAsync(cut);

        Assert.Equal(["EUR", "PLN", "USD"], CurrencyOptions(cut));
    }

    [Fact]
    public async Task Create_SendsWhatWasTyped_AndOpensTheNewAlert()
    {
        var handler = new AlertsHandler();
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenNewAsync(cut);

        await SaveAsync(cut);
        Assert.Contains("Give the alert a name.", cut.Markup);
        Assert.Contains("Enter a number.", cut.Markup);
        Assert.Null(handler.LastCreate);

        await Field(cut, "title").InputAsync("Fuel");
        Assert.DoesNotContain("Give the alert a name.", cut.Markup);
        await Field(cut, "limit").InputAsync("1 250,50");
        await SaveAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal("Fuel", Title(cut)));
        Assert.Contains("\"threshold\":1250.50", handler.LastCreate);
        Assert.Contains("Alert created.", Message);
        Assert.Contains("above 1,250.50 PLN", cut.Find("dl").TextContent);
        Assert.Empty(cut.FindAll("form"));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "Not saved. Nothing has changed.")]
    [InlineData(HttpStatusCode.InternalServerError, "may or may not be saved")]
    [InlineData(HttpStatusCode.NotFound, "was deleted in the meantime")]
    public async Task FailedSave_KeepsTheInput_AndClaimsOnlyWhatIsKnown(HttpStatusCode status, string expected)
    {
        var handler = new AlertsHandler { ChangeStatus = status };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await EditAsync(cut);
        await Field(cut, "title").InputAsync("Renamed");

        await SaveAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains(expected, cut.Find(".fm-alert-foot").TextContent));
        Assert.Equal("Renamed", Field(cut, "title").GetAttribute("value"));
        Assert.Null(_messages.Current);
        // Nobody deleted it in this test, so the list has it again after asking the server.
        cut.WaitForAssertion(() => Assert.Equal("Fresh alert", cut.Find(".fm-alert-open").TextContent));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.NotFound, true)]
    public async Task CancelAfterAnUnconfirmedSave_ShowsWhatTheServerHas(HttpStatusCode status, bool isGone)
    {
        var handler = new AlertsHandler { ChangeStatus = status };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await EditAsync(cut);
        await Field(cut, "title").InputAsync("Renamed");
        // Changed on the server, although it did not say so.
        handler.AlertTitle = "Renamed";
        if (isGone) handler.DeleteElsewhere();
        await SaveAsync(cut);
        cut.WaitForAssertion(() => Assert.Contains(isGone ? "No alerts yet" : ">Renamed</button>", cut.Find(".fm-alerts-list").InnerHtml));
        Assert.Equal("Renamed", Field(cut, "title").GetAttribute("value"));

        await cut.InvokeAsync(cut.Instance.OnEscapeAsync);

        if (isGone) Assert.Single(context.JSInterop.Invocations["history.back"]);
        else Assert.Equal("Renamed", Title(cut));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "Not saved. Nothing has changed.", 1)]
    [InlineData(HttpStatusCode.InternalServerError, "the alert may exist already", 2)]
    public async Task FailedCreate_KeepsTheForm_AndChecksTheListWhenItIsUnclear(HttpStatusCode status, string expected, int checks)
    {
        var handler = new AlertsHandler { ChangeStatus = status };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await FillNewAsync(cut);

        await SaveAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains(expected, cut.Find(".fm-alert-foot").TextContent));
        cut.WaitForAssertion(() => Assert.Equal(checks, handler.EvaluateCount));
        Assert.Equal("Fuel", Field(cut, "title").GetAttribute("value"));
    }

    [Fact]
    public async Task SecondSubmitWhileSaving_IsNotSent()
    {
        var handler = new AlertsHandler { DelayChange = true };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await FillNewAsync(cut);

        var first = SaveAsync(cut);
        var second = SaveAsync(cut);
        handler.CompleteChange();
        await first;
        await second;

        cut.WaitForAssertion(() => Assert.Equal("Fuel", Title(cut)));
        Assert.Equal(1, handler.ChangeCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "Alert created.")]
    [InlineData(HttpStatusCode.InternalServerError, "Fuel: The server did not confirm this")]
    public async Task LeavingWhileSaving_StaysAway_AndStillTellsTheResult(HttpStatusCode status, string expected)
    {
        var handler = new AlertsHandler { DelayChange = true, ChangeStatus = status };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await FillNewAsync(cut);
        var saving = SaveAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.ChangeCount));

        await LeaveAsync(context);
        handler.CompleteChange();
        await saving;

        // A page that was left does not render any more, so there is nothing to wait for in it.
        SpinWait.SpinUntil(() => _messages.Current is not null, TimeSpan.FromSeconds(5));
        Assert.Contains(expected, Message);
        Assert.EndsWith("/Transactions", Address(context));
    }

    [Fact]
    public async Task LeavingWhileSwitching_StillTellsThatItIsUnclear()
    {
        var handler = new AlertsHandler { DelayChange = true, ChangeStatus = HttpStatusCode.InternalServerError };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        var switching = ClickAsync(cut, "[role=switch]");
        cut.WaitForAssertion(() => Assert.Equal(1, handler.ChangeCount));

        await LeaveAsync(context);
        handler.CompleteChange();
        await switching;

        SpinWait.SpinUntil(() => _messages.Current is not null, TimeSpan.FromSeconds(5));
        Assert.Contains("Fresh alert may be on or off", Message);
        Assert.Null(_messages.Current?.ActionName);
    }

    [Fact]
    public async Task LeavingWhileLoading_StaysAway_WhenTheOpenAlertIsGone()
    {
        var handler = new AlertsHandler { DelayEvaluation = true };
        handler.DeleteElsewhere();
        await using var context = CreateContext(handler, new SnapshotStore { Snapshot = Snapshot("Cached alert") });
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"Alerts?alert={_alertId}");
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Equal("Cached alert", Title(cut)));
        cut.WaitForAssertion(() => Assert.Equal(1, handler.EvaluateCount));

        await LeaveAsync(context);
        handler.CompleteEvaluation(HttpStatusCode.OK);
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.EndsWith("/Transactions", Address(context));
    }

    [Fact]
    public async Task RefreshWhileEditing_KeepsWhatWasTyped_AlsoWhenTheAlertIsGone()
    {
        var handler = new AlertsHandler();
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await EditAsync(cut);
        await Field(cut, "title").InputAsync("Half typed");
        handler.DeleteElsewhere();

        await ClickAsync(cut, ".fm-alert-check");

        cut.WaitForAssertion(() => Assert.Contains("No alerts yet", cut.Markup));
        Assert.Equal("Half typed", Field(cut, "title").GetAttribute("value"));
    }

    [Fact]
    public async Task Escape_LeavesTheFormFirstAndThenTheAlert()
    {
        await using var context = CreateContext(new AlertsHandler(), new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await EditAsync(cut);

        await cut.InvokeAsync(cut.Instance.OnEscapeAsync);
        Assert.Empty(cut.FindAll("form"));
        Assert.Equal("Fresh alert", Title(cut));

        await cut.InvokeAsync(cut.Instance.OnEscapeAsync);
        Assert.Single(context.JSInterop.Invocations["history.back"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AlertWithoutAUsableCurrency_OpensAsAForm_AndSavingTurnsItOn(bool migrated)
    {
        var handler = migrated ? new AlertsHandler { Migrated = true } : new AlertsHandler { StoredCurrencyId = 999, StartDisabled = true };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Equal("Choose currency", cut.Find(".fm-alert-status").TextContent));
        Assert.True(Switch(cut).HasAttribute("disabled"));
        Assert.Empty(cut.Find(".fm-alert-now").TextContent);

        // The list re-renders on its own when the currencies arrive, and the page's markup can keep its old handler ids.
        await cut.InvokeAsync(() => cut.FindComponent<AlertList>().Find(".fm-alert-open").ClickAsync(new()));
        Assert.Contains("Choose a currency to turn this alert back on.", cut.Markup);
        Assert.Equal(string.Empty, Currency(cut));
        await SaveAsync(cut);
        Assert.Contains("Choose one.", cut.Markup);
        Assert.Null(handler.LastUpdate);

        await Field(cut, "currency").ChangeAsync("2");
        await SaveAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains("Alert saved and turned on.", Message));
        Assert.Contains("\"currencyId\":2", handler.LastUpdate);
        Assert.Contains("\"isEnabled\":true", handler.LastUpdate);
    }

    [Fact]
    public async Task EditingAnAlertThatIsOff_LeavesItOff()
    {
        var handler = new AlertsHandler { StartDisabled = true };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await EditAsync(cut);
        await SaveAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains("\"isEnabled\":false", handler.LastUpdate));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, "false", null)]
    [InlineData(HttpStatusCode.BadRequest, "true", "Fresh alert is still on.")]
    [InlineData(HttpStatusCode.InternalServerError, "true", "Fresh alert is still on.")]
    public async Task Switch_ShowsOnlyAConfirmedChange(HttpStatusCode status, string expectedChecked, string? expectedMessage)
    {
        var handler = new AlertsHandler { ChangeStatus = status };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);

        await ClickAsync(cut, "[role=switch]");

        if (expectedMessage is not null) cut.WaitForAssertion(() => Assert.Contains(expectedMessage, Message));
        cut.WaitForAssertion(() => Assert.Equal(expectedChecked, Switch(cut).GetAttribute("aria-checked")));
    }

    [Fact]
    public async Task UnconfirmedSwitch_WithoutAnyAnswer_SaysThatItIsUnclear()
    {
        var handler = new AlertsHandler { ChangeStatus = HttpStatusCode.InternalServerError };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        handler.EvaluationStatus = HttpStatusCode.ServiceUnavailable;

        await ClickAsync(cut, "[role=switch]");

        cut.WaitForAssertion(() => Assert.Contains("Fresh alert may be on or off", Message));
    }

    [Fact]
    public async Task CheckNow_SaysWhenSomeAlertsCouldNotBeChecked()
    {
        var handler = new AlertsHandler();
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        handler.HasEvaluationError = true;

        await ClickAsync(cut, ".fm-alert-check");

        cut.WaitForAssertion(() => Assert.Equal("Some alerts could not be checked.", Message));
        Assert.Equal("Couldn’t check", cut.Find(".fm-alert-status").TextContent);
    }

    [Fact]
    public async Task AlertThatWaitsForACurrency_CanBeDeletedFromItsForm()
    {
        var handler = new AlertsHandler { Migrated = true };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Equal("Choose currency", cut.Find(".fm-alert-status").TextContent));
        await OpenAsync(cut);

        await DeleteAsync(cut);

        Assert.Equal("Migrated alert deleted.", Message);
        _clock.Advance(StatusMessagesSetup.UndoTime);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.DeleteCount));
    }

    [Fact]
    public async Task SnapshotMiss_ShowsSkeletonUntilFreshResultsArrive()
    {
        var handler = new AlertsHandler { DelayEvaluation = true };
        var snapshots = new SnapshotStore();
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<AlertsPage>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".fm-alert-row--loading")));
        handler.CompleteEvaluation(HttpStatusCode.OK);
        cut.WaitForAssertion(() => Assert.Contains("Fresh alert", cut.Markup));
        Assert.Empty(cut.FindAll(".fm-alert-row--loading"));
        cut.WaitForAssertion(() => Assert.Equal("Fresh alert", snapshots.Snapshot!.Alerts[0].Title));
        Assert.Equal("alerts-page:v2:7", snapshots.LastKey);
    }

    [Fact]
    public async Task AnotherUsersSnapshot_IsRejected()
    {
        var handler = new AlertsHandler { DelayEvaluation = true };
        var foreignSnapshot = Snapshot("Other user's alert");
        foreignSnapshot.UserId = 8;
        var snapshots = new SnapshotStore { Snapshot = foreignSnapshot };
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<AlertsPage>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".fm-alert-row--loading")));
        Assert.DoesNotContain("Other user's alert", cut.Markup);
        handler.CompleteEvaluation(HttpStatusCode.OK);
        cut.WaitForAssertion(() => Assert.Equal(7, snapshots.Snapshot!.UserId));
    }

    [Theory]
    [InlineData("Fresh alert", 1)]
    [InlineData("Cached alert", 0)]
    public async Task Refresh_OnlyPersistsChangedRenderedContent(string freshTitle, int expectedWrites)
    {
        var handler = new AlertsHandler { AlertTitle = freshTitle };
        var snapshots = new SnapshotStore { Snapshot = Snapshot("Cached alert") };
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<AlertsPage>();

        cut.WaitForAssertion(() => Assert.Equal(1, handler.EvaluateCount));
        cut.WaitForAssertion(() => Assert.Contains(freshTitle, cut.Markup));
        Assert.Equal(expectedWrites, snapshots.WriteCount);
    }

    [Fact]
    public async Task Delete_HidesTheAlertAtOnce_AndSendsItWhenUndoIsOver()
    {
        var handler = new AlertsHandler();
        var snapshots = new SnapshotStore { Snapshot = Snapshot("Cached alert") };
        await using var context = CreateContext(handler, snapshots);
        var cut = Loaded(context);
        await OpenAsync(cut);

        await DeleteAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains("No alerts yet", cut.Markup));
        Assert.Equal("Fresh alert deleted.", Message);
        Assert.Single(context.JSInterop.Invocations["history.back"]);
        Assert.Equal(0, handler.DeleteCount);

        _clock.Advance(StatusMessagesSetup.UndoTime);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.DeleteCount));
        cut.WaitForAssertion(() => Assert.Empty(snapshots.Snapshot!.Alerts));
        Assert.True(snapshots.RemoveCount > 0);
        Assert.Contains("No alerts yet", cut.Markup);
    }

    [Fact]
    public async Task UndoAfterDelete_BringsTheAlertBack()
    {
        var handler = new AlertsHandler();
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await DeleteAsync(cut);
        cut.WaitForAssertion(() => Assert.Contains("No alerts yet", cut.Markup));

        await cut.InvokeAsync(_messages.PressAsync);

        cut.WaitForAssertion(() => Assert.Equal("Fresh alert", cut.Find(".fm-alert-open").TextContent));
        _clock.Advance(StatusMessagesSetup.UndoTime);
        Assert.Equal(0, handler.DeleteCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, false, "Fresh alert was not deleted. The server refused it.")]
    [InlineData(HttpStatusCode.InternalServerError, false, "Fresh alert was not deleted. It is still there.")]
    [InlineData(HttpStatusCode.InternalServerError, true, null)]
    [InlineData(HttpStatusCode.NotFound, true, null)]
    public async Task UnconfirmedDelete_TellsWhatTheServerHas(HttpStatusCode status, bool isGone, string? expected)
    {
        var handler = new AlertsHandler { ChangeStatus = status, DeletesAnyway = isGone };
        await using var context = CreateContext(handler, new SnapshotStore());
        var cut = Loaded(context);
        await OpenAsync(cut);
        await DeleteAsync(cut);

        _clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.Equal(1, handler.DeleteCount));
        cut.WaitForAssertion(() => Assert.Equal(expected, _messages.Current?.Text));
        if (isGone) cut.WaitForAssertion(() => Assert.Contains("No alerts yet", cut.Markup));
        else cut.WaitForAssertion(() => Assert.Equal("Fresh alert", cut.Find(".fm-alert-open").TextContent));
    }

    [Fact]
    public async Task LeavingThePage_StillSendsTheDelete_AndForgetsTheSavedCopy()
    {
        var handler = new AlertsHandler();
        var snapshots = new SnapshotStore();
        await using var context = CreateContext(handler, snapshots);
        var cut = Loaded(context);
        await OpenAsync(cut);
        await DeleteAsync(cut);

        // Called off a busy dispatcher, bUnit forgets the components before it detaches them, so nothing is disposed.
        await context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);
        _clock.Advance(StatusMessagesSetup.UndoTime);

        SpinWait.SpinUntil(() => snapshots.RemoveCount > 0, TimeSpan.FromSeconds(5));
        Assert.Equal(1, handler.DeleteCount);
        Assert.Equal(1, snapshots.RemoveCount);
    }

    [Fact]
    public async Task CheckNow_PersistsLatestRenderedResults()
    {
        var handler = new AlertsHandler();
        var snapshots = new SnapshotStore { Snapshot = Snapshot("Cached alert") };
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Equal("Fresh alert", snapshots.Snapshot!.Alerts[0].Title));

        handler.AlertTitle = "Updated alert";
        cut.WaitForAssertion(() => Assert.Null(cut.Find(".fm-alert-check").GetAttribute("aria-busy")));
        await ClickAsync(cut, ".fm-alert-check");

        cut.WaitForAssertion(() => Assert.Contains("Alerts checked.", Message));
        Assert.Equal("Updated alert", snapshots.Snapshot!.Alerts[0].Title);
        Assert.Contains("Updated alert", cut.Markup);
        Assert.Equal(2, handler.EvaluateCount);
    }

    [Fact]
    public async Task Mutation_SupersedesOlderEvaluationResponse()
    {
        var handler = new AlertsHandler { DelayFirstEvaluation = true };
        var snapshots = new SnapshotStore { Snapshot = Snapshot("Cached alert") };
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Equal(1, handler.EvaluateCount));

        await OpenAsync(cut);
        await DeleteAsync(cut);
        _clock.Advance(StatusMessagesSetup.UndoTime);
        cut.WaitForAssertion(() => Assert.Contains("No alerts yet", cut.Markup));
        handler.CompleteEvaluation(HttpStatusCode.OK);

        cut.WaitForAssertion(() => Assert.Empty(snapshots.Snapshot!.Alerts));
        Assert.Contains("No alerts yet", cut.Markup);
    }

    private static IRenderedComponent<AlertsPage> Loaded(BunitContext context)
    {
        var cut = context.Render<AlertsPage>();
        cut.WaitForAssertion(() => Assert.Equal("Fresh alert", cut.Find(".fm-alert-open").TextContent));
        // The currencies come on their own.
        cut.WaitForAssertion(() => Assert.Matches("[A-Z]{3}$", cut.Find(".fm-alert-rule").TextContent));
        return cut;
    }

    private static Task OpenAsync(IRenderedComponent<AlertsPage> cut) => ClickAsync(cut, ".fm-alert-open");

    private static Task OpenNewAsync(IRenderedComponent<AlertsPage> cut) => ClickAsync(cut, ".fm-alert-new");

    private static async Task FillNewAsync(IRenderedComponent<AlertsPage> cut)
    {
        await OpenNewAsync(cut);
        await Field(cut, "title").InputAsync("Fuel");
        await Field(cut, "limit").InputAsync("100");
    }

    private static async Task LeaveAsync(BunitContext context)
    {
        // Called off a busy dispatcher, bUnit forgets the components before it detaches them, so nothing is disposed.
        await context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("Transactions");
    }

    private static Task EditAsync(IRenderedComponent<AlertsPage> cut) => cut.InvokeAsync(() => Field(cut, "edit").ClickAsync(new()));

    private static Task SaveAsync(IRenderedComponent<AlertsPage> cut) => cut.InvokeAsync(() => cut.Find("form").SubmitAsync());

    // Find and click in one dispatcher turn, so a render in between cannot replace the element.
    private static Task ClickAsync(IRenderedComponent<AlertsPage> cut, string selector) =>
        cut.InvokeAsync(() => cut.Find(selector).ClickAsync(new()));

    private static Task DeleteAsync(IRenderedComponent<AlertsPage> cut) => cut.InvokeAsync(() => Field(cut, "delete").ClickAsync(new()));

    private static IElement Field(IRenderedComponent<AlertsPage> cut, string spot) => cut.Find($"#fm-alerts-card [data-spot={spot}]");

    private static IElement Switch(IRenderedComponent<AlertsPage> cut) => cut.Find("[role=switch]");

    private static string Title(IRenderedComponent<AlertsPage> cut) => cut.Find("#fm-alerts-card-title").TextContent;

    private string Message => _messages.Current?.Text ?? string.Empty;

    private static string Address(BunitContext context) => context.Services.GetRequiredService<NavigationManager>().Uri;

    private static string? Currency(IRenderedComponent<AlertsPage> cut) => Field(cut, "currency").GetAttribute("value");

    private static IEnumerable<string> CurrencyOptions(IRenderedComponent<AlertsPage> cut) =>
        Field(cut, "currency").QuerySelectorAll("option").Select(option => option.TextContent);

    private static AlertsPageSnapshot Snapshot(string title) => new()
    {
        UserId = 7,
        Alerts = [Alert(title)],
        Outcomes = [Outcome()],
    };

    private static FinancialAlertDto Alert(string title, bool migrated = false, int? currencyId = 0, bool disabled = false) => new(
        _alertId, 7, title, AlertType.AccountBalance, !migrated && !disabled,
        AlertComparisonOperator.GreaterThan, 100m, AlertEvaluationPeriod.CurrentMonth,
        migrated ? null : currencyId, null, null, null, null, AlertTriggerStatus.Healthy,
        null, null, new DateTime(2026, 9, 1), null);

    private static AlertEvaluationOutcome Outcome(bool migrated = false, int matches = 0, bool all = false) => new(
        _alertId, migrated ? "Migrated alert" : "Fresh alert", AlertType.AccountBalance,
        migrated ? AlertTriggerStatus.Disabled : AlertTriggerStatus.Healthy,
        false, null, false, DeDuplicationReason.None, 50m, 100m,
        AlertComparisonOperator.GreaterThan, "stable", "Healthy",
        DateTime.UtcNow, new Dictionary<string, string>(),
        MatchingTransactions: [.. Enumerable.Range(1, all ? matches : Math.Min(matches, 5))
            .Select(id => new AlertTransactionReference(id, new DateTime(2026, 9, id), id, $"Purchase {id}", null, "PLN"))],
        MatchingTransactionCount: matches);

    private BunitContext CreateContext(AlertsHandler handler, SnapshotStore snapshots, HttpStatusCode ownedCurrencies = HttpStatusCode.OK)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        _messages = context.AddStatusMessages(_clock);
        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = 7,
            UserName = "guest",
            Password = string.Empty,
            UserRole = UserRole.User
        });
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton<ISnapshotService>(snapshots);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(
            new SnapshotRefreshCoordinator(snapshots, NullLogger<SnapshotRefreshCoordinator>.Instance));
        context.Services.AddSingleton(new FinancialAlertsHttpClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost/")
        }));
        context.Services.AddSingleton(new CurrencyHttpClient(new HttpClient(new CurrenciesHandler())
        {
            BaseAddress = new Uri("http://localhost/")
        }));
        context.Services.AddSingleton(new TransactionLogHttpClient(new HttpClient(new OwnedCurrenciesHandler(ownedCurrencies))
        {
            BaseAddress = new Uri("http://localhost/")
        }));
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        settings.Setup(service => service.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        return context;
    }

    // The currency codes of the user's own transactions: PLN and USD, but none in EUR.
    private sealed class OwnedCurrenciesHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = status == HttpStatusCode.OK ? JsonContent.Create(new List<string> { "PLN", "USD" }) : new StringContent("unavailable")
            });
    }

    private sealed class CurrenciesHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new List<Currency> { new(2, "USD", "$"), DefaultCurrency.PLN, new(1, "EUR", "€") })
            });
    }

    private sealed class SnapshotStore : ISnapshotService
    {
        public AlertsPageSnapshot? Snapshot { get; set; }
        public int WriteCount { get; private set; }
        public int RemoveCount { get; private set; }
        public string? LastKey { get; private set; }

        public Task<T?> GetAsync<T>(string key) where T : FinanceManager.Components.Shared.Models.SnapshotBase
        {
            LastKey = key;
            return Task.FromResult(Snapshot as T);
        }

        public Task SetAsync<T>(string key, T snapshot) where T : FinanceManager.Components.Shared.Models.SnapshotBase
        {
            Snapshot = (AlertsPageSnapshot)(object)snapshot;
            WriteCount++;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key)
        {
            Snapshot = null;
            RemoveCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class AlertsHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource<HttpStatusCode> _evaluationResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _change = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<FinancialAlertDto> _created = [];
        private bool _deleted;
        private bool? _isEnabled;

        public bool DelayEvaluation { get; init; }
        public bool DelayFirstEvaluation { get; init; }
        public bool IsEmpty { get; init; }
        public string AlertTitle { get; set; } = "Fresh alert";
        public bool Migrated { get; init; }
        public int? StoredCurrencyId { get; init; } = 0;
        public bool StartDisabled { get; init; }
        public int MatchCount { get; init; }
        public HttpStatusCode EvaluationStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode AllMatchesStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode ChangeStatus { get; init; } = HttpStatusCode.OK;
        public bool DeletesAnyway { get; init; }
        public bool DelayChange { get; init; }
        public bool HasEvaluationError { get; set; }
        public int ChangeCount { get; private set; }
        public string? LastUpdate { get; private set; }
        public string? LastCreate { get; private set; }
        public int GetCount { get; private set; }
        public int EvaluateCount { get; private set; }
        public int DeleteCount { get; private set; }

        private List<FinancialAlertDto> Alerts => _deleted || IsEmpty
            ? [.. _created]
            : [Stored, .. _created];

        private FinancialAlertDto Stored
        {
            get
            {
                var alert = Alert(Migrated ? "Migrated alert" : AlertTitle, Migrated, StoredCurrencyId, StartDisabled);
                return alert with { IsEnabled = _isEnabled ?? alert.IsEnabled };
            }
        }

        public void DeleteElsewhere() => _deleted = true;

        public void CompleteChange() => _change.TrySetResult();

        public void CompleteEvaluation(HttpStatusCode status) => _evaluationResult.TrySetResult(status);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            if (request.Method == HttpMethod.Get)
            {
                GetCount++;
                return Answer(HttpStatusCode.OK, Alerts);
            }

            if (path.EndsWith("includeAllMatchingTransactions=true", StringComparison.Ordinal))
                return Answer(AllMatchesStatus, Outcome(matches: MatchCount, all: true));

            if (path.EndsWith("/evaluate", StringComparison.Ordinal))
            {
                EvaluateCount++;
                var status = DelayEvaluation || DelayFirstEvaluation && EvaluateCount == 1
                    ? await _evaluationResult.Task.WaitAsync(cancellationToken)
                    : EvaluationStatus;
                return Answer(status, Alerts.Select(alert => Outcome(Migrated, MatchCount) with
                {
                    AlertId = alert.Id,
                    Status = HasEvaluationError ? AlertTriggerStatus.Error : alert.IsEnabled ? AlertTriggerStatus.Healthy : AlertTriggerStatus.Disabled
                }).ToList());
            }

            ChangeCount++;
            if (DelayChange) await _change.Task.WaitAsync(cancellationToken);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            if (request.Method == HttpMethod.Delete)
            {
                DeleteCount++;
                _deleted |= DeletesAnyway;
            }

            if (ChangeStatus is not (HttpStatusCode.OK or HttpStatusCode.NoContent)) return new(ChangeStatus);
            if (request.Method == HttpMethod.Delete) _deleted = true;
            if (request.Method == HttpMethod.Patch) _isEnabled = body == "true";
            if (request.Method == HttpMethod.Put)
            {
                LastUpdate = body;
                _isEnabled = body.Contains("\"isEnabled\":true", StringComparison.Ordinal);
                return Answer(HttpStatusCode.OK, Stored);
            }

            if (request.Method != HttpMethod.Post) return new(HttpStatusCode.NoContent);
            LastCreate = body;
            var command = System.Text.Json.JsonSerializer.Deserialize<CreateFinancialAlert>(body, System.Text.Json.JsonSerializerOptions.Web)!;
            _created.Add(Alert(command.Title, currencyId: command.CurrencyId) with { Id = Guid.NewGuid(), Threshold = command.Threshold });
            return Answer(HttpStatusCode.Created, _created[^1]);
        }

        private static HttpResponseMessage Answer<T>(HttpStatusCode status, T content) =>
            new(status) { Content = (int)status < 300 ? JsonContent.Create(content) : new StringContent("unavailable") };
    }
}
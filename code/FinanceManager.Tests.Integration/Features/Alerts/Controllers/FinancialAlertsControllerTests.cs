using FinanceManager.Application.Alerts.Models;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Alerts.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public sealed class FinancialAlertsControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _testUserId = 735;
    private static readonly Mock<IFinancialAlertService> _serviceMock = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        _serviceMock.Reset();
        services.AddSingleton(_serviceMock.Object);
    }

    [Theory]
    [InlineData("evaluate")]
    [InlineData("limits/0")]
    public async Task FailedCheck_IsNotAnEmptySuccess(string route)
    {
        Authorize("user", _testUserId, UserRole.User);
        _serviceMock.Setup(x => x.EvaluateAlertsAsync(_testUserId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Failed read"));

        var response = await Client.PostAsync($"api/FinancialAlerts/{route}", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Get_ForAuthenticatedUser_ReturnsOnlyTheirAlerts()
    {
        var alert = CreateAlert(_testUserId, "Low cash");
        _serviceMock
            .Setup(x => x.GetAlertsAsync(_testUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([alert]);
        Authorize("user", _testUserId, UserRole.User);

        var response = await Client.GetAsync("api/FinancialAlerts", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<List<FinancialAlertDto>>(TestContext.Current.CancellationToken);
        var returned = Assert.Single(result!);
        Assert.Equal(alert.Id, returned.Id);
        Assert.Equal("Low cash", returned.Title);
        _serviceMock.Verify(x => x.GetAlertsAsync(_testUserId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Get_WithoutAuthentication_ReturnsUnauthorized()
    {
        var response = await Client.GetAsync("api/FinancialAlerts", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        _serviceMock.Verify(x => x.GetAlertsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_ForAuthenticatedUser_ReturnsCreatedAlert()
    {
        Authorize("user", _testUserId, UserRole.User);
        var command = new CreateFinancialAlert(
            "Restaurant spend",
            AlertType.CategorySpending,
            AlertComparisonOperator.GreaterThan,
            1000m,
            AlertEvaluationPeriod.CurrentMonth,
            LabelName: "Restaurants");
        var created = CreateAlert(_testUserId, command.Title, command.AlertType);
        _serviceMock
            .Setup(x => x.CreateAlertAsync(_testUserId, It.IsAny<CreateFinancialAlert>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(created);

        var response = await Client.PostAsJsonAsync("api/FinancialAlerts", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<FinancialAlertDto>(TestContext.Current.CancellationToken);
        Assert.Equal(created.Id, result!.Id);
        _serviceMock.Verify(x => x.CreateAlertAsync(
            _testUserId,
            It.Is<CreateFinancialAlert>(x => x.Title == command.Title && x.AlertType == command.AlertType),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_WithInvalidTitle_ReturnsBadRequestWithoutCallingService()
    {
        Authorize("user", _testUserId, UserRole.User);
        var command = new CreateFinancialAlert(
            " ",
            AlertType.AccountBalance,
            AlertComparisonOperator.LessThan,
            3000m);

        var response = await Client.PostAsJsonAsync("api/FinancialAlerts", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _serviceMock.Verify(x => x.CreateAlertAsync(It.IsAny<int>(), It.IsAny<CreateFinancialAlert>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_WithUndefinedEnumValues_ReturnsBadRequestWithoutCallingService()
    {
        Authorize("user", _testUserId, UserRole.User);
        var command = new CreateFinancialAlert(
            "Invalid enum",
            (AlertType)999,
            (AlertComparisonOperator)999,
            100m,
            (AlertEvaluationPeriod)999);

        var response = await Client.PostAsJsonAsync("api/FinancialAlerts", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _serviceMock.Verify(x => x.CreateAlertAsync(It.IsAny<int>(), It.IsAny<CreateFinancialAlert>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Update_ForAuthenticatedUser_ReturnsUpdatedAlert()
    {
        Authorize("user", _testUserId, UserRole.User);
        var alertId = Guid.NewGuid();
        var command = new UpdateFinancialAlert(
            "Updated alert",
            AlertType.MerchantSpending,
            true,
            AlertComparisonOperator.GreaterThanOrEqual,
            1250m,
            AlertEvaluationPeriod.Last30Days,
            MerchantName: "Market");
        var updated = CreateAlert(_testUserId, command.Title, AlertType.MerchantSpending);
        updated.Id = alertId;
        _serviceMock
            .Setup(x => x.UpdateAlertAsync(_testUserId, alertId, It.IsAny<UpdateFinancialAlert>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(updated);

        var response = await Client.PutAsJsonAsync($"api/FinancialAlerts/{alertId}", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<FinancialAlertDto>(TestContext.Current.CancellationToken);
        Assert.Equal(alertId, result!.Id);
        _serviceMock.Verify(x => x.UpdateAlertAsync(
            _testUserId,
            alertId,
            It.Is<UpdateFinancialAlert>(x => x.Title == command.Title && x.AlertType == AlertType.MerchantSpending),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_WithUndefinedAlertType_ReturnsBadRequestWithoutCallingService()
    {
        Authorize("user", _testUserId, UserRole.User);
        var command = new UpdateFinancialAlert(
            "Invalid enum",
            (AlertType)999,
            true,
            AlertComparisonOperator.GreaterThan,
            100m);

        var response = await Client.PutAsJsonAsync($"api/FinancialAlerts/{Guid.NewGuid()}", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _serviceMock.Verify(x => x.UpdateAlertAsync(
            It.IsAny<int>(),
            It.IsAny<Guid>(),
            It.IsAny<UpdateFinancialAlert>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetEnabled_AndDelete_UseAuthenticatedUser()
    {
        Authorize("user", _testUserId, UserRole.User);
        var alertId = Guid.NewGuid();
        _serviceMock
            .Setup(x => x.SetEnabledAsync(_testUserId, alertId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SetAlertEnabledStatus.Updated);
        _serviceMock
            .Setup(x => x.DeleteAlertAsync(_testUserId, alertId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var patch = await Client.PatchAsJsonAsync($"api/FinancialAlerts/{alertId}/enabled", false, TestContext.Current.CancellationToken);
        var delete = await Client.DeleteAsync($"api/FinancialAlerts/{alertId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        _serviceMock.Verify(x => x.SetEnabledAsync(_testUserId, alertId, false, It.IsAny<CancellationToken>()), Times.Once);
        _serviceMock.Verify(x => x.DeleteAlertAsync(_testUserId, alertId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_WithCurrencyRuleViolation_ReturnsBadRequestWithoutCallingCreate()
    {
        Authorize("user", _testUserId, UserRole.User);
        var command = new CreateFinancialAlert("Low cash", AlertType.AccountBalance, AlertComparisonOperator.LessThan, 100m);
        _serviceMock
            .Setup(x => x.ValidateCurrencyAsync(AlertType.AccountBalance, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync("Select a currency for this alert.");

        var response = await Client.PostAsJsonAsync("api/FinancialAlerts", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Select a currency", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        _serviceMock.Verify(x => x.CreateAlertAsync(It.IsAny<int>(), It.IsAny<CreateFinancialAlert>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_WithPlnCurrency_PassesTheCurrencyToTheService()
    {
        Authorize("user", _testUserId, UserRole.User);
        var command = new CreateFinancialAlert("Low cash", AlertType.AccountBalance, AlertComparisonOperator.LessThan, 100m, CurrencyId: 0);
        _serviceMock
            .Setup(x => x.CreateAlertAsync(_testUserId, It.IsAny<CreateFinancialAlert>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateAlert(_testUserId, command.Title));

        var response = await Client.PostAsJsonAsync("api/FinancialAlerts", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        _serviceMock.Verify(x => x.ValidateCurrencyAsync(AlertType.AccountBalance, 0, It.IsAny<CancellationToken>()), Times.Once);
        _serviceMock.Verify(x => x.CreateAlertAsync(_testUserId, It.Is<CreateFinancialAlert>(c => c.CurrencyId == 0), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_WithCurrencyRuleViolation_ReturnsBadRequestWithoutCallingUpdate()
    {
        Authorize("user", _testUserId, UserRole.User);
        var command = new UpdateFinancialAlert("Sub", AlertType.SubscriptionPriceChange, true, AlertComparisonOperator.GreaterThan, 0m, CurrencyId: 1);
        _serviceMock
            .Setup(x => x.ValidateCurrencyAsync(AlertType.SubscriptionPriceChange, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync("Subscription alerts do not use a currency.");

        var response = await Client.PutAsJsonAsync($"api/FinancialAlerts/{Guid.NewGuid()}", command, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _serviceMock.Verify(x => x.UpdateAlertAsync(It.IsAny<int>(), It.IsAny<Guid>(), It.IsAny<UpdateFinancialAlert>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetEnabled_ReturnsBadRequest_WhenTheAlertStillNeedsACurrency()
    {
        Authorize("user", _testUserId, UserRole.User);
        var alertId = Guid.NewGuid();
        _serviceMock
            .Setup(x => x.SetEnabledAsync(_testUserId, alertId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SetAlertEnabledStatus.CurrencyRequired);

        var response = await Client.PatchAsJsonAsync($"api/FinancialAlerts/{alertId}/enabled", true, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Select a currency before enabling", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SetEnabled_ReturnsBadRequest_WhenTheStoredCurrencyNoLongerExists()
    {
        Authorize("user", _testUserId, UserRole.User);
        var alertId = Guid.NewGuid();
        _serviceMock
            .Setup(x => x.SetEnabledAsync(_testUserId, alertId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SetAlertEnabledStatus.CurrencyInvalid);

        var response = await Client.PatchAsJsonAsync($"api/FinancialAlerts/{alertId}/enabled", true, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("currency does not exist", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SetEnabled_ReturnsNotFound_ForUnknownAlert()
    {
        Authorize("user", _testUserId, UserRole.User);
        _serviceMock
            .Setup(x => x.SetEnabledAsync(_testUserId, It.IsAny<Guid>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SetAlertEnabledStatus.NotFound);

        var response = await Client.PatchAsJsonAsync($"api/FinancialAlerts/{Guid.NewGuid()}/enabled", true, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_ForGuestWithNegativeId_ReadsTheirAlerts()
    {
        const int guestId = -735;
        _serviceMock
            .Setup(x => x.GetAlertsAsync(guestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateAlert(guestId, "Guest alert")]);
        Authorize("guest", guestId, UserRole.User);

        var response = await Client.GetAsync("api/FinancialAlerts", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _serviceMock.Verify(x => x.GetAlertsAsync(guestId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Get_ForUserIdZero_IsForbidden()
    {
        Authorize("zero", 0, UserRole.User);

        var response = await Client.GetAsync("api/FinancialAlerts", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        _serviceMock.Verify(x => x.GetAlertsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(AlertTriggerStatus.Healthy, HttpStatusCode.OK)]
    [InlineData(AlertTriggerStatus.Error, HttpStatusCode.InternalServerError)]
    public async Task DashboardLimits_OnlyReturnsCheckedValues(AlertTriggerStatus status, HttpStatusCode expected)
    {
        Authorize("user", _testUserId, UserRole.User);
        var outcome = new AlertEvaluationOutcome(Guid.NewGuid(), "Groceries", AlertType.CategorySpending, status,
            false, null, false, DeDuplicationReason.None, 75m, 100m, AlertComparisonOperator.GreaterThan, "", "",
            DateTime.UtcNow, new Dictionary<string, string> { ["CurrencyCode"] = "PLN" });
        _serviceMock.Setup(x => x.EvaluateAlertsAsync(_testUserId, It.IsAny<CancellationToken>())).ReturnsAsync([outcome]);

        var response = await Client.PostAsync("api/FinancialAlerts/limits/0", null, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
        {
            var rows = await response.Content.ReadFromJsonAsync<List<AlertLimit>>(TestContext.Current.CancellationToken);
            Assert.Equal(new AlertLimit(outcome.AlertId, "Groceries", false, AlertComparisonOperator.GreaterThan,
                .75m, 75m, 100m), Assert.Single(rows!));
        }
    }

    [Fact]
    public async Task Evaluate_ReturnsDeterministicOutcome()
    {
        Authorize("user", _testUserId, UserRole.User);
        var alert = CreateAlert(_testUserId, "Large purchase", AlertType.LargeTransaction);
        var outcome = new AlertEvaluationOutcome(
            alert.Id,
            alert.Title,
            alert.AlertType,
            AlertTriggerStatus.Triggered,
            IsTriggered: true,
            TriggeredAt: DateTime.UtcNow,
            IsSuppressed: false,
            DeDuplicationReason.None,
            CurrentValue: 2500m,
            Threshold: 2000m,
            ComparisonOperator: AlertComparisonOperator.GreaterThan,
            ConditionFingerprint: "large-1",
            Message: "Large transaction",
            EvaluatedAt: DateTime.UtcNow,
            Context: new Dictionary<string, string>());
        _serviceMock
            .Setup(x => x.EvaluateAlertsAsync(_testUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([outcome]);

        var response = await Client.PostAsync("api/FinancialAlerts/evaluate", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<List<AlertEvaluationOutcome>>(TestContext.Current.CancellationToken);
        var returned = Assert.Single(result!);
        Assert.True(returned.IsTriggered);
        Assert.Equal(2500m, returned.CurrentValue);
        _serviceMock.Verify(x => x.EvaluateAlertsAsync(_testUserId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EvaluateSingle_DetailedRequestIncludesAllMatchingTransactionsFlag()
    {
        Authorize("user", _testUserId, UserRole.User);
        var alert = CreateAlert(_testUserId, "Large purchase", AlertType.LargeTransaction);
        var outcome = new AlertEvaluationOutcome(
            alert.Id,
            alert.Title,
            alert.AlertType,
            AlertTriggerStatus.Triggered,
            IsTriggered: true,
            TriggeredAt: DateTime.UtcNow,
            IsSuppressed: false,
            DeDuplicationReason.None,
            CurrentValue: 2500m,
            Threshold: 2000m,
            ComparisonOperator: AlertComparisonOperator.GreaterThan,
            ConditionFingerprint: "large-1",
            Message: "Large transaction",
            EvaluatedAt: DateTime.UtcNow,
            Context: new Dictionary<string, string>(),
            MatchingTransactionCount: 6,
            OccurrenceCount: 6);
        _serviceMock
            .Setup(x => x.EvaluateAlertAsync(
                _testUserId,
                alert.Id,
                It.IsAny<CancellationToken>(),
                true))
            .ReturnsAsync(outcome);

        var response = await Client.PostAsync(
            $"api/FinancialAlerts/{alert.Id}/evaluate?includeAllMatchingTransactions=true",
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<AlertEvaluationOutcome>(TestContext.Current.CancellationToken);
        Assert.Equal(6, result!.MatchingTransactionCount);
        _serviceMock.Verify(x => x.EvaluateAlertAsync(
            _testUserId,
            alert.Id,
            It.IsAny<CancellationToken>(),
            true), Times.Once);
    }

    private static FinancialAlert CreateAlert(int userId, string title, AlertType type = AlertType.AccountBalance) =>
        new(userId, title, type, AlertComparisonOperator.GreaterThan, 100m);
}
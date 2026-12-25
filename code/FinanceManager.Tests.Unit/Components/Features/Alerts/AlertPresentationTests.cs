using FinanceManager.Application.Alerts.Models;
using FinanceManager.Components.Features.Alerts.Components;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Enums;

namespace FinanceManager.Tests.Unit.Components.Features.Alerts;

[Trait("Category", "Unit")]
public sealed class AlertPresentationTests
{
    [Theory]
    [InlineData(AlertComparisonOperator.GreaterThan, ">")]
    [InlineData(AlertComparisonOperator.GreaterThanOrEqual, ">=")]
    [InlineData(AlertComparisonOperator.LessThan, "<")]
    [InlineData(AlertComparisonOperator.LessThanOrEqual, "<=")]
    [InlineData(AlertComparisonOperator.Equal, "=")]
    [InlineData(AlertComparisonOperator.NotEqual, "!=")]
    public void ComparisonSymbol_UsesUserFacingOperators(AlertComparisonOperator comparison, string expected)
    {
        Assert.Equal(expected, AlertPresentation.ComparisonSymbol(comparison));
    }

    private static readonly DateTime _now = new(2026, 11, 23, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TransactionLinkFiltersTheTransactionLogByDescriptionAndCurrency()
    {
        var transaction = new AlertTransactionReference(
            EntryId: 34,
            PostingDate: new DateTime(2026, 11, 2),
            Amount: 7895m,
            Description: "Card payment",
            ContractorDetails: "Example Store",
            CurrencyCode: "PLN");

        Assert.Equal("/Transactions?search=Card%20payment&currency=PLN&range=Month", AlertPresentation.TransactionHref(transaction, _now));
        Assert.Equal("Example Store · 2 Nov 2026", AlertPresentation.TransactionLabel(transaction));
    }

    [Fact]
    public void TransactionLink_FallsBackToContractorThenToJustTheRange()
    {
        var withContractor = new AlertTransactionReference(1, new DateTime(2026, 11, 2), 5m, " ", "Example Store");
        var withoutText = new AlertTransactionReference(2, new DateTime(2026, 11, 2), 5m, "", null);

        Assert.Equal("/Transactions?search=Example%20Store&range=Month", AlertPresentation.TransactionHref(withContractor, _now));
        Assert.Equal("/Transactions?range=Month", AlertPresentation.TransactionHref(withoutText, _now));
    }

    // The log opens on three months unless told otherwise, so every link must reach back to the posting date.
    [Theory]
    [InlineData("2026-11-02", "range=Month")]
    [InlineData("2026-10-30", "range=1M")]
    [InlineData("2026-09-10", "range=3M")]
    [InlineData("2026-07-01", "range=6M")]
    [InlineData("2026-03-01", "range=YTD")]
    [InlineData("2025-12-31", "from=2025-12-31")]
    [InlineData("2024-02-29", "from=2024-02-29")]
    public void TransactionLink_ReachesBackToThePostingDate(string postingDate, string expectedRange)
    {
        var transaction = new AlertTransactionReference(1, DateTime.Parse(postingDate, System.Globalization.CultureInfo.InvariantCulture), 5m, "Rent", null, "PLN");

        Assert.EndsWith($"&{expectedRange}", AlertPresentation.TransactionHref(transaction, _now));
    }

    [Fact]
    public void ComparisonDetail_AppendsTheCurrencyCodeToBothSides()
    {
        var outcome = new AlertEvaluationOutcome(
            Guid.NewGuid(), "Low cash", AlertType.AccountBalance, AlertTriggerStatus.Triggered,
            true, _now, false, DeDuplicationReason.None, 50m, 100m,
            AlertComparisonOperator.LessThan, "x", "m", _now, new Dictionary<string, string> { ["CurrencyCode"] = "EUR" });

        Assert.Equal("50.00 EUR < 100.00 EUR", AlertPresentation.ComparisonDetail(outcome));
    }

    [Fact]
    public void TypeLabel_NamesTheBalanceAlertCashBalance()
    {
        Assert.Equal("Cash balance", AlertPresentation.TypeLabel(AlertType.AccountBalance));
    }

    [Fact]
    public void RuleLabel_NamesWhatIsWatchedAndTheLimit()
    {
        var category = Alert(AlertType.CategorySpending, currencyId: 0);

        Assert.Equal("Cash balance > 100.00 PLN", AlertPresentation.RuleLabel(Alert(AlertType.AccountBalance, 0), "PLN"));
        Assert.Equal("One purchase > 100.00 PLN", AlertPresentation.RuleLabel(Alert(AlertType.LargeTransaction, 0), "PLN"));
        Assert.Equal("All labels > 100.00 PLN", AlertPresentation.RuleLabel(category, "PLN"));
        Assert.Equal("Dining > 100.00 PLN", AlertPresentation.RuleLabel(category with { LabelName = "Dining" }, "PLN"));
        Assert.Equal("One label > 100.00 PLN", AlertPresentation.RuleLabel(category with { LabelId = 3 }, "PLN"));
        Assert.Equal("All merchants > 100.00 PLN", AlertPresentation.RuleLabel(Alert(AlertType.MerchantSpending, 0), "PLN"));
        Assert.Equal("Subscription price change > 100.00", AlertPresentation.RuleLabel(Alert(AlertType.SubscriptionPriceChange, null), null));
    }

    [Theory]
    [InlineData(AlertType.AccountBalance, false, "50.00 PLN")]
    [InlineData(AlertType.LargeTransaction, false, "None")]
    [InlineData(AlertType.LargeTransaction, true, "50.00 PLN")]
    [InlineData(AlertType.SubscriptionPriceChange, false, "None")]
    [InlineData(AlertType.SubscriptionPriceChange, true, "+50.00")]
    public void ValueLabel_SaysNoneOnlyWhenNothingMatches(AlertType type, bool isTriggered, string expected)
    {
        var alert = Alert(type, 0) with { IsEnabled = true };

        Assert.Equal(expected, AlertPresentation.ValueLabel(alert, Outcome(isTriggered ? AlertTriggerStatus.Triggered : AlertTriggerStatus.Healthy), "PLN"));
    }

    [Fact]
    public void ValueLabel_IsMissingWithoutACheckOfTheAlertAsItIs()
    {
        var on = Alert(AlertType.AccountBalance, 0) with { IsEnabled = true };

        Assert.Null(AlertPresentation.ValueLabel(on, null, "PLN"));
        Assert.Null(AlertPresentation.ValueLabel(on, Outcome(AlertTriggerStatus.Error), "PLN"));
        Assert.Null(AlertPresentation.ValueLabel(on, Outcome(AlertTriggerStatus.Disabled), "PLN"));
        Assert.Null(AlertPresentation.ValueLabel(on with { IsEnabled = false }, Outcome(AlertTriggerStatus.Healthy), "PLN"));
    }

    [Fact]
    public void NeedsCurrency_AlsoCoversAStoredCurrencyThatIsNotInTheCatalog()
    {
        var orphaned = Alert(AlertType.AccountBalance, currencyId: 999);
        IReadOnlySet<int> catalog = new HashSet<int> { 0, 1 };

        Assert.True(AlertPresentation.NeedsCurrency(orphaned, catalog));
        Assert.False(AlertPresentation.NeedsCurrency(orphaned));
        Assert.False(AlertPresentation.NeedsCurrency(Alert(AlertType.AccountBalance, currencyId: 0), catalog));
        Assert.True(AlertPresentation.NeedsCurrency(Alert(AlertType.AccountBalance, currencyId: null)));
        Assert.False(AlertPresentation.NeedsCurrency(Alert(AlertType.SubscriptionPriceChange, currencyId: null)));
    }

    [Fact]
    public void Status_ClaimsNothingThatWasNotChecked()
    {
        var off = Alert(AlertType.AccountBalance, currencyId: 0);
        var on = off with { IsEnabled = true };

        Assert.Equal("Choose currency", Status(Alert(AlertType.AccountBalance, currencyId: null), null));
        Assert.Equal("Off", Status(off, Outcome(AlertTriggerStatus.Healthy)));
        Assert.Equal("OK", Status(on, Outcome(AlertTriggerStatus.Healthy)));
        Assert.Equal("Triggered", Status(on, Outcome(AlertTriggerStatus.Triggered)));
        Assert.Equal("Couldn’t check", Status(on, Outcome(AlertTriggerStatus.Error)));
        Assert.Equal("Not checked", Status(on, Outcome(AlertTriggerStatus.Disabled)));
        Assert.Equal("Not checked", Status(on, null));
        Assert.Equal("Checking…", AlertPresentation.StatusLabel(on, null, null, isChecking: true));

        static string Status(FinancialAlertDto alert, AlertEvaluationOutcome? outcome) => AlertPresentation.StatusLabel(alert, outcome, null, isChecking: false);
    }

    private static AlertEvaluationOutcome Outcome(AlertTriggerStatus status) => new(
        Guid.NewGuid(), "Alert", AlertType.AccountBalance, status, status == AlertTriggerStatus.Triggered, null, false, DeDuplicationReason.None,
        50m, 100m, AlertComparisonOperator.GreaterThan, "x", "m", _now, new Dictionary<string, string>());

    private static FinancialAlertDto Alert(AlertType type, int? currencyId) =>
        new(Guid.NewGuid(), 1, "Alert", type, false, AlertComparisonOperator.GreaterThan, 100m, AlertEvaluationPeriod.CurrentMonth,
            currencyId, null, null, null, null, AlertTriggerStatus.Healthy, null, null, DateTime.UtcNow, null);
}
using FinanceManager.Components.Features.Alerts.Models;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Enums;

namespace FinanceManager.Tests.Unit.Components.Features.Alerts;

[Trait("Category", "Unit")]
public class AlertFormModelTests
{
    [Fact]
    public void ToCreateCommand_SendsOnlyTheTargetFieldsOfTheSelectedType()
    {
        var form = new AlertFormModel
        {
            Title = "  Groceries  ",
            Limit = "10",
            AlertType = AlertType.CategorySpending,
            CurrencyId = 7,
            LabelName = " Food ",
            MerchantName = "Lidl",
        };

        var command = form.ToCreateCommand();

        Assert.Equal("Groceries", command.Title);
        Assert.Equal(7, command.CurrencyId);
        Assert.Equal("Food", command.LabelName);
        Assert.Null(command.MerchantName);
    }

    [Theory]
    [InlineData(AlertType.AccountBalance, true)]
    [InlineData(AlertType.CategorySpending, true)]
    [InlineData(AlertType.MerchantSpending, true)]
    [InlineData(AlertType.LargeTransaction, true)]
    [InlineData(AlertType.SubscriptionPriceChange, false)]
    public void TargetCurrencyId_OnlyForCashAlertTypes(AlertType type, bool requiresCurrency)
    {
        var form = new AlertFormModel { AlertType = type, CurrencyId = 3 };

        Assert.Equal(requiresCurrency, form.RequiresCurrency);
        Assert.Equal(requiresCurrency ? 3 : null, form.TargetCurrencyId);
    }

    [Fact]
    public void Validate_RequiresACurrencyForCashAlertsOnly()
    {
        var form = new AlertFormModel { Title = "x", Limit = "1", AlertType = AlertType.LargeTransaction, CurrencyId = null };
        Assert.Equal(AlertFormModel.CurrencyField, form.Validate().FirstField);

        form.CurrencyId = 0; // PLN has id 0 and is a valid choice
        Assert.Equal(AlertFormErrors.None, form.Validate());

        form.CurrencyId = null;
        form.AlertType = AlertType.SubscriptionPriceChange;
        Assert.Equal(AlertFormErrors.None, form.Validate());
    }

    [Fact]
    public void Validate_NamesTheFirstFieldFromTheTop()
    {
        var form = new AlertFormModel { Title = " ", Limit = "ten" };

        Assert.Equal(AlertFormModel.TitleField, form.Validate().FirstField);
        form.Title = "x";
        Assert.Equal(AlertFormModel.LimitField, form.Validate().FirstField);
    }

    [Theory]
    [InlineData("500", "500")]
    [InlineData("2,000.00", "2000")]
    [InlineData("2,000", "2000")]
    [InlineData("1,250,000", "1250000")]
    [InlineData("12,5", "12.5")]
    [InlineData("1 250,50", "1250.50")]
    [InlineData("1.250,50", "1250.50")]
    [InlineData("-3.25", "-3.25")]
    [InlineData("", null)]
    [InlineData("1250,500", "1250.5")]
    [InlineData("0,125", "0.125")]
    [InlineData("1.250.000", "1250000")]
    [InlineData("12.5,", null)]
    [InlineData("1,2,3", null)]
    [InlineData("1,25,000", null)]
    [InlineData("1.2.3", null)]
    [InlineData("12 PLN", null)]
    public void Threshold_ReadsBothWaysOfWritingANumber(string text, string? expected) =>
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), new AlertFormModel { Limit = text }.Threshold);

    [Theory]
    [InlineData("1234567.89")]
    [InlineData("0.125")]
    [InlineData("-1000")]
    public void FromDto_WritesTheLimitSoThatItReadsBackTheSame(string text)
    {
        var limit = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var dto = new FinancialAlertDto(Guid.NewGuid(), 1, "x", AlertType.AccountBalance, true, AlertComparisonOperator.LessThan, limit,
            AlertEvaluationPeriod.CurrentMonth, 0, null, null, null, null, AlertTriggerStatus.Healthy, null, null, DateTime.UtcNow, null);

        Assert.Equal(limit, AlertFormModel.FromDto(dto).Threshold);
    }

    [Fact]
    public void FromDto_MigratedAlertWithoutCurrency_KeepsTheCurrencyBlank()
    {
        var dto = new FinancialAlertDto(Guid.NewGuid(), 1, "Old", AlertType.AccountBalance, false,
            AlertComparisonOperator.LessThan, 100m, AlertEvaluationPeriod.CurrentMonth, null, null, null, null, null,
            AlertTriggerStatus.Healthy, null, null, DateTime.UtcNow, null);

        var form = AlertFormModel.FromDto(dto);

        Assert.Null(form.CurrencyId);
        Assert.NotNull(form.Validate().Currency);
    }

    [Fact]
    public void ToUpdateCommand_BlankMerchant_IsNull()
    {
        var form = new AlertFormModel { Title = "Shop", Limit = "10", AlertType = AlertType.MerchantSpending, MerchantName = "   ", IsEnabled = false };

        var command = form.ToUpdateCommand();

        Assert.Null(command.MerchantName);
        Assert.False(command.IsEnabled);
    }
}
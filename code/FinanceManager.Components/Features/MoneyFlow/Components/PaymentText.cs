using FinanceManager.Components.Features.MoneyFlow.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.MoneyFlow.Components;

/// <summary>What a screen reader hears for payments and balances of the forecast.</summary>
internal static class PaymentText
{
    /// <summary>e.g. <c>Water bill, quarterly payment, Friday 15 January, -148.20 PLN</c>.</summary>
    public static string Spoken(ForecastPayment payment, string currency)
    {
        var kind = payment.IsIncome ? "income" : "payment";
        if (payment.Cadence != RecurringCadence.Monthly) kind = $"{payment.Cadence.ToString().ToLowerInvariant()} {kind}";
        return $"{payment.Name}, {kind}, {ForecastText.SpokenDay(payment.Date)}, {MoneyFormatter.FormatSigned(payment.Amount, currency)}";
    }

    public static string SpokenBalance(decimal balance, string currency) =>
        (balance < 0m ? "below zero, " : string.Empty) + MoneyFormatter.Format(balance, currency);
}
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

public sealed record LabelSpendingModel(List<LabelSpending> Items, List<string> SkippedCurrencies);
using FinanceManager.Application.Alerts.Models;
using FinanceManager.Domain.Insights.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

public sealed record WorthALookModel(IReadOnlyList<AlertLimit> Limits, IReadOnlyList<FinancialInsight> Notes);
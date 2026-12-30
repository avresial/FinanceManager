using FinanceManager.Components.Shared.Models;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// Persisted snapshot of the dashboard overview so the page can paint its last-rendered
/// state instantly on re-navigation, then reconcile against a fresh API response.
/// </summary>
public sealed class DashboardOverviewSnapshot : SnapshotBase
{
    public int UserId { get; set; }
    public int CurrencyId { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }

    public List<TimeSeriesModel> NetWorthSeries { get; set; } = [];
    public List<string> NetWorthSkippedCurrencies { get; set; } = [];
    public List<TimeSeriesModel> NetCashFlowSeries { get; set; } = [];
    public List<string> NetCashFlowSkippedCurrencies { get; set; } = [];
    public List<TimeSeriesModel> ClosingBalanceSeries { get; set; } = [];
    public List<string> ClosingBalanceSkippedCurrencies { get; set; } = [];
    public List<NameValueResult> LiabilitiesPerType { get; set; } = [];
    public List<NameValueResult> LiabilitiesPerPosition { get; set; } = [];
    public List<string> LabelsSkippedCurrencies { get; set; } = [];
    public List<LabelSpending> LabelsValue { get; set; } = [];
    public List<NameValueResult> AssetsPerType { get; set; } = [];
    public List<NameValueResult> AssetsPerPosition { get; set; } = [];
    public List<NameValueResult> ExpenseDistribution { get; set; } = [];

    public static DashboardOverviewSnapshot FromDto(DashboardOverviewDto dto) => new()
    {
        FetchedAtUtc = DateTime.UtcNow,
        UserId = dto.UserId,
        CurrencyId = dto.CurrencyId,
        StartDate = dto.StartDate,
        EndDate = dto.EndDate,
        NetWorthSeries = dto.NetWorthSeries,
        NetWorthSkippedCurrencies = dto.NetWorthSkippedCurrencies,
        NetCashFlowSeries = dto.NetCashFlowSeries,
        NetCashFlowSkippedCurrencies = dto.NetCashFlowSkippedCurrencies,
        ClosingBalanceSeries = dto.ClosingBalanceSeries,
        ClosingBalanceSkippedCurrencies = dto.ClosingBalanceSkippedCurrencies,
        LiabilitiesPerType = dto.LiabilitiesPerType,
        LiabilitiesPerPosition = dto.LiabilitiesPerPosition,
        LabelsValue = dto.LabelsValue,
        LabelsSkippedCurrencies = dto.LabelsSkippedCurrencies,
        AssetsPerType = dto.AssetsPerType,
        AssetsPerPosition = dto.AssetsPerPosition,
        ExpenseDistribution = dto.ExpenseDistribution,
    };

    public DashboardOverviewDto ToDto() => new()
    {
        UserId = UserId,
        CurrencyId = CurrencyId,
        StartDate = StartDate,
        EndDate = EndDate,
        NetWorthSeries = NetWorthSeries,
        NetWorthSkippedCurrencies = NetWorthSkippedCurrencies,
        NetCashFlowSeries = NetCashFlowSeries,
        NetCashFlowSkippedCurrencies = NetCashFlowSkippedCurrencies,
        ClosingBalanceSeries = ClosingBalanceSeries,
        ClosingBalanceSkippedCurrencies = ClosingBalanceSkippedCurrencies,
        LiabilitiesPerType = LiabilitiesPerType,
        LiabilitiesPerPosition = LiabilitiesPerPosition,
        LabelsValue = LabelsValue,
        LabelsSkippedCurrencies = LabelsSkippedCurrencies,
        AssetsPerType = AssetsPerType,
        AssetsPerPosition = AssetsPerPosition,
        ExpenseDistribution = ExpenseDistribution,
    };
}
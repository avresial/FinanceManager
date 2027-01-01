using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FinanceManager.Application.Dashboard;

internal static class Registration
{
    public static IServiceCollection AddDashboardApplication(this IServiceCollection services)
    {
        services.AddScoped<DashboardQueryService>();
        services.AddScoped<IDashboardQueryService, CachingDashboardQueryService>();
        services.AddScoped<ITransactionLogService, TransactionLogService>();
        services.AddScoped<TransactionCashBalanceService>();
        services.AddScoped<TransactionHoldingsValueService>();
        services.AddScoped<TransactionDailyValuesService>();
        services.AddScoped<ITransactionTopMoversService, TransactionTopMoversService>();
        services.AddSingleton<ICacheInvalidator, CacheInvalidator>();
        return services;
    }
}
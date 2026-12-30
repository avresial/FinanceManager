using FinanceManager.Application.Administration;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Application.Assets;
using FinanceManager.Application.Currencies;
using FinanceManager.Application.Dashboard;
using FinanceManager.Application.Identity;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Insights;
using FinanceManager.Application.Labels;
using FinanceManager.Application.MoneyFlow;
using FinanceManager.Application.Portfolio;
using FinanceManager.Application.Shared.Maintenance;
using FinanceManager.Application.Shared.Time;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Application.Transactions;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace FinanceManager.Application;

public static class ServiceCollectionExtension
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<IDateTimeProvider, DateTimeProvider>()
                .AddScoped<ISettingsService, SettingsService>()
                .AddScoped<PricingProvider>()
                .AddScoped<AuthenticationStateProvider, CustomAuthenticationStateProvider>();
        return services;
    }

    public static IServiceCollection AddApplicationApi(this IServiceCollection services)
    {
        // Identity must come before Transactions and Labels: seeders run in
        // ISeeder registration order (admin/test users, then transaction
        // detail seeders, then labels).
        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddScoped<IMaintenanceKeyService, MaintenanceKeyService>();

        services
            .AddIdentityApplication()
            .AddAssetsApplication()
            .AddCurrenciesApplication()
            .AddTransactionsApplication()
            .AddPortfolioApplication()
            .AddLabelsApplication()
            .AddSingleton<IAlertConditionEvaluator, CashBalanceConditionEvaluator>()
            .AddSingleton<IAlertConditionEvaluator, CategorySpendingConditionEvaluator>()
            .AddSingleton<IAlertConditionEvaluator, MerchantSpendingConditionEvaluator>()
            .AddSingleton<IAlertConditionEvaluator, LargeTransactionConditionEvaluator>()
            .AddSingleton<IAlertConditionEvaluator, SubscriptionPriceChangeConditionEvaluator>()
            .AddScoped<IFinancialAlertEvaluator, FinancialAlertEvaluator>()
            .AddScoped<IFinancialAlertService, FinancialAlertService>()
            .AddScoped<AlertLimitService>()
            .AddInsightsApplication()
            .AddMoneyFlowApplication()
            .AddDashboardApplication()
            .AddAdministrationApplication()
            .AddTransactionRulesApplication();

        return services;
    }
}
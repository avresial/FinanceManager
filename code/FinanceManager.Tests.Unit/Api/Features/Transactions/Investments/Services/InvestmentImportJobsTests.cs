using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Transactions.Investments.Services;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Api.Features.Transactions.Investments.Services;

[Trait("Category", "Unit")]
public class InvestmentImportJobsTests
{
    [Fact]
    public void QueuedJobsReserveOnlyTheirOwnOwnerSlot()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var jobs = new InvestmentImportJobs(Mock.Of<IServiceScopeFactory>(), cache, NullLogger<InvestmentImportJobs>.Instance, Mock.Of<IGuestSessionStore>());
        InvestmentTradeImportRow[] rows = [new(2, new(2026, 3, 16), "CSPX", InvestmentTransactionTypeDto.Buy, 1m, 500m, "USD")];

        Assert.Equal(InvestmentImportJobs.StartOutcome.Queued, jobs.Start(71, null, rows, out var first));
        Assert.Equal(InvestmentImportJobs.StartOutcome.OwnerBusy, jobs.Start(71, null, rows, out var rejected));
        Assert.Equal(Guid.Empty, rejected);
        Assert.Equal(InvestmentImportJobs.StartOutcome.Queued, jobs.Start(72, null, rows, out var other));
        Assert.NotEqual(first, other);
    }

    [Fact]
    public async Task GuestJob_AfterTheSessionEnded_FailsWithoutTouchingAnyDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        var scopes = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var jobs = new InvestmentImportJobs(scopes.Object, cache, NullLogger<InvestmentImportJobs>.Instance, Mock.Of<IGuestSessionStore>());

        jobs.Start(-7, -7, [new(2, new(2026, 3, 16), "CSPX", InvestmentTransactionTypeDto.Buy, 1m, 500m, "USD")], out var id);
        await jobs.StartAsync(ct);
        while (jobs.GetStatus(-7, id) is { IsComplete: false })
            await Task.Delay(10, ct);
        await jobs.StopAsync(ct);

        Assert.Equal((0, 1), (jobs.GetStatus(-7, id)!.Imported, jobs.GetStatus(-7, id)!.Failed));
        scopes.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(InvestmentTransactionCommandException.SaveUnconfirmedCode, 1)]
    [InlineData("transaction_creation_failed", 0)]
    public async Task AlertsAreEvaluatedWhenAFailedTradeMayHaveBeenSaved(string failureCode, int evaluations)
    {
        var ct = TestContext.Current.CancellationToken;
        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(x => x.Get(15, It.IsAny<CancellationToken>())).ReturnsAsync(new AssetListing { Id = 15, IsActive = true, TradingCurrency = "USD" });
        var trades = new Mock<IInvestmentTransactionRepository>();
        trades.Setup(x => x.GetByUser(71, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var writer = new Mock<IInvestmentTransactionService>();
        writer.Setup(x => x.AddOwnerBatchAsync(It.IsAny<IReadOnlyList<CreateInvestmentTradeRequest>>(), 71, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new InvestmentTransactionCommandException(failureCode, "failed")]);
        var plan = new Mock<IUserPlanVerifier>();
        plan.Setup(x => x.CanAddMoreEntries(71, It.IsAny<int>())).ReturnsAsync(true);
        var alerts = new Mock<IFinancialAlertService>();
        // A timeout in the check must not report the finished import as failed.
        alerts.Setup(x => x.EvaluateAlertsAsync(71, It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException("timeout"));
        await using var services = new ServiceCollection()
            .AddSingleton(alerts.Object)
            .AddSingleton(new InvestmentTradeImportService(Mock.Of<IInvestmentInstrumentSearchService>(), Mock.Of<IInstrumentImportService>(),
                listings.Object, trades.Object, writer.Object, new ImportEntryLimitValidator(plan.Object), NullLogger<InvestmentTradeImportService>.Instance))
            .BuildServiceProvider();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var jobs = new InvestmentImportJobs(services.GetRequiredService<IServiceScopeFactory>(), cache, NullLogger<InvestmentImportJobs>.Instance, Mock.Of<IGuestSessionStore>());

        jobs.Start(71, null, [new(2, new(2026, 3, 16), "listing:15", InvestmentTransactionTypeDto.Buy, 1m, 500m, "USD")], out var id);
        await jobs.StartAsync(ct);
        while (jobs.GetStatus(71, id) is { IsComplete: false })
            await Task.Delay(10, ct);
        await jobs.StopAsync(ct);

        Assert.Equal(1, jobs.GetStatus(71, id)!.Failed);
        Assert.DoesNotContain("The import could not finish. Try again.", jobs.GetStatus(71, id)!.Errors);
        alerts.Verify(x => x.EvaluateAlertsAsync(71, It.IsAny<CancellationToken>()), Times.Exactly(evaluations));
    }
}
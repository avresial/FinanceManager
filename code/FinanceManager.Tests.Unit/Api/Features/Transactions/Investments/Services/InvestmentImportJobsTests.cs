using FinanceManager.Api.Features.Transactions.Investments.Services;
using FinanceManager.Contracts.Transactions.Investments;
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
        using var jobs = new InvestmentImportJobs(Mock.Of<IServiceScopeFactory>(), cache, NullLogger<InvestmentImportJobs>.Instance);
        InvestmentTradeImportRow[] rows = [new(2, new(2026, 3, 16), "CSPX", InvestmentTransactionTypeDto.Buy, 1m, 500m, "USD")];

        Assert.Equal(InvestmentImportJobs.StartOutcome.Queued, jobs.Start(71, null, rows, out var first));
        Assert.Equal(InvestmentImportJobs.StartOutcome.OwnerBusy, jobs.Start(71, null, rows, out var rejected));
        Assert.Equal(Guid.Empty, rejected);
        Assert.Equal(InvestmentImportJobs.StartOutcome.Queued, jobs.Start(72, null, rows, out var other));
        Assert.NotEqual(first, other);
    }
}
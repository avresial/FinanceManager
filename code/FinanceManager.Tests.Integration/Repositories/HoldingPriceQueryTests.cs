using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Portfolio.Valuation;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Data.Common;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public class HoldingPriceQueryTests
{
    [Fact]
    public async Task OneAndManyListings_ReadTheSameNumberOfQueries_AndBoundTheResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), "PostgreSQL requires Docker.");
        var counter = new ReadCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct)).AddInterceptors(counter);
        await using var db = new AppDbContext(options.Options);
        await db.Database.EnsureCreatedAsync(ct);
        var date = new DateOnly(2025, 6, 1);
        var service = new HoldingPricesService(new InvestmentTransactionRepository(db), new AssetListingRepository(db),
            new PriceQuoteRepository(db), new BondTransactionRepository(db), new BondDashboardContext(new BondDetailsRepository(db)),
            new MoneyFlowRateCache(Mock.Of<ICurrencyExchangeService>(MockBehavior.Strict)), NullLogger<HoldingPricesService>.Instance);

        foreach (var count in new[] { 1, HoldingPricesService.MaxHoldings + 1 })
        {
            for (var i = 0; i < count; i++)
            {
                var listing = new AssetListing { Asset = new Asset { Name = $"Share {i}" }, Ticker = $"T{count}-{i}" };
                db.InvestmentTransactions.Add(new InvestmentTransaction
                {
                    AssetListing = listing,
                    UserId = count,
                    TradeDate = date,
                    Type = InvestmentTransactionType.Buy,
                    Quantity = 2,
                    UnitPrice = 10,
                    Currency = "PLN"
                });
                db.PriceQuotes.Add(new PriceQuote
                {
                    AssetListing = listing,
                    Currency = "PLN",
                    Price = 12,
                    PriceTime = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
                });
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            counter.Reads = 0;
            var portfolio = await service.GetAsync(count, DefaultCurrency.PLN, date, ct);
            // Units, listing metadata, bond balances, names, quotes and trades.
            Assert.Equal(6, counter.Reads);
            Assert.Equal(Math.Min(count, HoldingPricesService.MaxHoldings), portfolio.Holdings.Count);
            Assert.Equal(count - portfolio.Holdings.Count, portfolio.Omitted);
            Assert.All(portfolio.Holdings, h =>
            {
                Assert.Equal(53, h.Prices.Length);
                Assert.Equal(24m, h.Value);
            });
        }
    }

    private sealed class ReadCounter : DbCommandInterceptor
    {
        public int Reads { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Reads++;
            return ValueTask.FromResult(result);
        }
    }
}
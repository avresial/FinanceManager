using FinanceManager.Application.Backfill.Currencies;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Backfill;

[Trait("Category", "Unit")]
public class CurrencyPairDiscoveryServiceTests
{
    private readonly Mock<IInvestmentTransactionRepository> _transactions = new();
    private readonly Mock<IAssetListingRepository> _listings = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ICurrencyRepository> _currencies = new();

    private CurrencyPairDiscoveryService CreateSut() => new(
        _transactions.Object,
        _listings.Object,
        _users.Object,
        _currencies.Object,
        NullLogger<CurrencyPairDiscoveryService>.Instance);

    [Fact]
    public async Task BuildsNormalizedCrossProductOfTradedAndPreferredCurrencies()
    {
        var ct = TestContext.Current.CancellationToken;
        long[] listingIds = [1, 2, 1, 3, 4, 5];
        _transactions.Setup(x => x.GetDistinctAssetListingIds(ct)).ReturnsAsync(listingIds);
        _listings.Setup(x => x.GetByIds(listingIds, ct)).ReturnsAsync(
        [
            new AssetListing { Id = 2, TradingCurrency = " usd " },
            new AssetListing { Id = 5, TradingCurrency = "gbp" },
            new AssetListing { Id = 4, TradingCurrency = " " },
            new AssetListing { Id = 1, TradingCurrency = "GBX" },
        ]);

        _users.Setup(x => x.GetDistinctPreferredCurrencyIds(It.IsAny<CancellationToken>())).ReturnsAsync([0, 1]);
        _currencies.Setup(x => x.GetCurrency(0, It.IsAny<CancellationToken>())).ReturnsAsync(DefaultCurrency.PLN);
        _currencies.Setup(x => x.GetCurrency(1, It.IsAny<CancellationToken>())).ReturnsAsync(DefaultCurrency.USD);

        var pairs = await CreateSut().GetPairsAsync(ct);

        // Sources {GBP, USD} × targets {PLN, USD}, excluding USD→USD.
        Assert.Equal(
            new CurrencyPair[]
            {
                new("GBP", "PLN"),
                new("GBP", "USD"),
                new("USD", "PLN"),
            },
            pairs);
        _listings.Verify(x => x.GetByIds(listingIds, ct), Times.Once);
        _listings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NoListingsOrUsers_ReturnsNoPairs()
    {
        _transactions.Setup(x => x.GetDistinctAssetListingIds(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _users.Setup(x => x.GetDistinctPreferredCurrencyIds(It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var pairs = await CreateSut().GetPairsAsync(TestContext.Current.CancellationToken);

        Assert.Empty(pairs);
        _listings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CancellationDuringBatchRead_StopsBeforeLoadingPreferredCurrencies()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var ct = cancellation.Token;
        long[] listingIds = [1];
        _transactions.Setup(x => x.GetDistinctAssetListingIds(ct)).ReturnsAsync(listingIds);
        _listings.Setup(x => x.GetByIds(listingIds, ct)).ReturnsAsync(() =>
        {
            cancellation.Cancel();
            return [];
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => CreateSut().GetPairsAsync(ct));

        _users.VerifyNoOtherCalls();
    }
}
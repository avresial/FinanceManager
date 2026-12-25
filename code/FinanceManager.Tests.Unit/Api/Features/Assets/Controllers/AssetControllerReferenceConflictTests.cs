using FinanceManager.Api.Features.Assets.Controllers;
using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace FinanceManager.Tests.Unit.Api.Features.Assets.Controllers;

[Trait("Category", "Unit")]
public class AssetControllerReferenceConflictTests
{
    private readonly Mock<IAssetRepository> _assets = new();
    private readonly Mock<IAssetListingRepository> _listings = new();
    private readonly Mock<IMarketDataSymbolRepository> _symbols = new();

    private AssetController Controller() => new(
        _assets.Object, _listings.Object, _symbols.Object, Mock.Of<IPriceQuoteRepository>(), Mock.Of<ICurrencyRepository>());

    [Theory]
    [InlineData(AssetReferenceConflictReason.Transactions, "transactions")]
    [InlineData(AssetReferenceConflictReason.Dividends, "dividends")]
    [InlineData(AssetReferenceConflictReason.SavedPrices, "saved-prices")]
    [InlineData(AssetReferenceConflictReason.LastListing, "last-listing")]
    [InlineData(AssetReferenceConflictReason.HasListings, "listings")]
    public async Task DeleteAsset_InUse_IsConflictWithStableReason(AssetReferenceConflictReason reason, string expectedReason)
    {
        _assets.Setup(x => x.Delete(7, It.IsAny<CancellationToken>(), true)).ThrowsAsync(new AssetReferenceConflictException(reason));

        var problem = AssertConflict(await Controller().DeleteAsset(7, TestContext.Current.CancellationToken, onlyEmpty: true));

        Assert.Equal(expectedReason, problem.Extensions["reason"]);
        Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
    }

    [Fact]
    public async Task DeleteListing_SavedPrices_IsConflict()
    {
        _listings.Setup(x => x.Delete(3, It.IsAny<CancellationToken>())).ThrowsAsync(new AssetReferenceConflictException(AssetReferenceConflictReason.SavedPrices));

        var problem = AssertConflict(await Controller().DeleteListing(3, TestContext.Current.CancellationToken));

        Assert.Equal("saved-prices", problem.Extensions["reason"]);
    }

    [Fact]
    public async Task DeleteSymbol_SavedPrices_IsConflict()
    {
        _symbols.Setup(x => x.Delete(5, It.IsAny<CancellationToken>())).ThrowsAsync(new AssetReferenceConflictException(AssetReferenceConflictReason.SavedPrices));

        var problem = AssertConflict(await Controller().DeleteSymbol(5, TestContext.Current.CancellationToken));

        Assert.Equal("saved-prices", problem.Extensions["reason"]);
    }

    [Fact]
    public async Task DeleteSymbol_UnrelatedDatabaseFailure_IsNotConflictAndPropagates()
    {
        _symbols.Setup(x => x.Delete(5, It.IsAny<CancellationToken>())).ThrowsAsync(new DbUpdateException("disk full"));

        await Assert.ThrowsAsync<DbUpdateException>(() => Controller().DeleteSymbol(5, TestContext.Current.CancellationToken));
    }

    private static ProblemDetails AssertConflict(IActionResult result)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, objectResult.StatusCode);
        return Assert.IsType<ProblemDetails>(objectResult.Value);
    }
}
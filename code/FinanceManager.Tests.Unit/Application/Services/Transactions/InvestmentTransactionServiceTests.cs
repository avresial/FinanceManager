using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Extensions.Logging;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Transactions;

[Collection("Application")]
[Trait("Category", "Unit")]
public class InvestmentTransactionServiceTests
{
    private readonly Mock<IAssetListingRepository> _listingRepository = new();
    private readonly Mock<IInvestmentTransactionRepository> _transactionRepository = new();
    private readonly Mock<IInvestmentInstrumentSearchService> _searchService = new();
    private readonly Mock<IInstrumentImportService> _importService = new();
    private readonly Mock<IAtomicOperation> _atomicOperation = new();
    private readonly Mock<ICacheInvalidator> _cacheInvalidator = new();
    private readonly Mock<ICurrencyRepository> _currencyRepository = new();
    private readonly ILogger<InvestmentTransactionService> _logger =
        LoggerFactory.Create(_ => { }).CreateLogger<InvestmentTransactionService>();

    [Fact]
    public async Task AddAsync_ValidatesExternalInstrumentBeforeStartingAtomicOperation()
    {
        var instrument = new InstrumentDiscoveryResultDto
        {
            DisplayName = "Corporate Bond",
            Ticker = "BOND1",
            ExchangeMic = "XLON",
            TradingCurrency = "USD",
            SecurityType = "Bond"
        };
        _searchService.Setup(x => x.ResolveExternalResultAsync("result", It.IsAny<CancellationToken>()))
            .ReturnsAsync(instrument);
        _importService.Setup(x => x.ValidateForTransactionAsync(instrument, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InstrumentImportException("instrument_import_failed", "Only stocks and ETFs can be added to an investment transaction."));

        var service = CreateService();
        var request = new CreateInvestmentTradeRequest(null, InvestmentTransactionTypeDto.Buy, 1m, 100m, "USD", new DateOnly(2026, 1, 1),
            ExternalInstrumentResultId: "result");

        var exception = await Assert.ThrowsAsync<InvestmentTransactionCommandException>(() =>
            service.AddOwnerAsync(request, 91, TestContext.Current.CancellationToken));

        Assert.Equal("instrument_import_failed", exception.Code);
        _atomicOperation.Verify(
            x => x.ExecuteAsync(
                It.IsAny<Func<CancellationToken, Task<InvestmentTransactionDto>>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        _transactionRepository.Verify(
            x => x.Add(It.IsAny<InvestmentTransaction>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AddAsync_WithExternalInstrument_ValidatesProviderDataOnceAndImportsInsideTheTransaction()
    {
        var instrument = new InstrumentDiscoveryResultDto
        {
            Source = "AlphaVantage",
            DisplayName = "Vanguard FTSE All-World UCITS ETF",
            Ticker = "VWCE",
            ExchangeMic = "XETR",
            ExchangeCode = "XETRA",
            ExchangeName = "Xetra",
            TradingCurrency = "EUR",
            ProviderSymbol = "VWCE.DEX",
            SecurityType = "ETF",
            Warnings = ["Identity was not confirmed by OpenFIGI; check the exchange and currency before saving."]
        };
        var resolved = new MarketDataSymbolResolution(MarketDataProvider.AlphaVantage, 100, "resolved", "VWCE.DEX", "XETRA", "EUR");
        _searchService.Setup(x => x.ResolveExternalResultAsync("result", It.IsAny<CancellationToken>()))
            .ReturnsAsync(instrument);
        _importService.Setup(x => x.ValidateForTransactionAsync(instrument, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidatedInstrumentImport(instrument, [resolved]));
        _importService.Setup(x => x.ImportValidatedAsync(It.Is<ValidatedInstrumentImport>(x => x.Instrument == instrument), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImportedInstrumentDto
            {
                AssetListingId = 42,
                MarketDataSymbolId = 9,
                Ticker = "VWCE",
                TradingCurrency = "EUR",
                ProviderResults = [resolved]
            });
        _atomicOperation
            .Setup(x => x.ExecuteAsync(
                It.IsAny<Func<CancellationToken, Task<InvestmentTransactionDto>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<InvestmentTransactionDto>> operation, CancellationToken ct) => operation(ct));
        _transactionRepository
            .Setup(x => x.Add(It.IsAny<InvestmentTransaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((InvestmentTransaction transaction, CancellationToken _) => { transaction.EntryId = 7; return transaction; });
        _transactionRepository
            .Setup(x => x.Get(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvestmentTransaction
            {
                EntryId = 7,
                AssetListingId = 42,
                AssetListing = new AssetListing
                {
                    Id = 42,
                    Ticker = "VWCE",
                    ExchangeMic = "XETR",
                    TradingCurrency = "EUR",
                    MarketDataSymbols = [new MarketDataSymbol { Provider = MarketDataProvider.AlphaVantage, Symbol = "VWCE.DEX", IsEnabled = true }]
                },
                Type = InvestmentTransactionType.Buy,
                Quantity = 1m,
                UnitPrice = 100m,
                Currency = "EUR",
                TradeDate = new DateOnly(2026, 1, 1)
            });

        var request = new CreateInvestmentTradeRequest(null, InvestmentTransactionTypeDto.Buy, 1m, 100m, "EUR", new DateOnly(2026, 1, 1),
            ExternalInstrumentResultId: "result");
        var result = await CreateService().AddOwnerAsync(request, 91, TestContext.Current.CancellationToken);

        Assert.Equal(7, result.Id);
        Assert.Equal(42, result.AssetListingId);
        Assert.True(result.AutomaticPricesAvailable);
        _importService.Verify(x => x.ValidateForTransactionAsync(instrument, It.IsAny<CancellationToken>()), Times.Once);
        _importService.Verify(x => x.ImportValidatedAsync(It.Is<ValidatedInstrumentImport>(x => x.Instrument == instrument), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddAsync_WithExternalInstrumentMissingVenueCurrencyAndPrices_SavesTransactionAndFlagsAutomaticPricesUnavailable()
    {
        var incomplete = new InstrumentDiscoveryResultDto
        {
            Source = "OpenFIGI",
            DisplayName = "VANG FTSE AW USDA",
            Ticker = "VWCE",
            ExchangeMic = null,
            ExchangeCode = "GF",
            TradingCurrency = null,
            SecurityType = null
        };
        _searchService.Setup(x => x.ResolveExternalResultAsync("incomplete-id", It.IsAny<CancellationToken>()))
            .ReturnsAsync(incomplete);
        _importService.Setup(x => x.ValidateForTransactionAsync(incomplete, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidatedInstrumentImport(incomplete, []));
        _importService.Setup(x => x.ImportValidatedAsync(It.Is<ValidatedInstrumentImport>(x => x.Instrument == incomplete), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImportedInstrumentDto
            {
                AssetId = 15,
                AssetListingId = 55,
                MarketDataSymbolId = null,
                Ticker = "VWCE",
                ExchangeName = "GF",
                TradingCurrency = string.Empty,
                CreatedAsset = true,
                CreatedListing = true,
                CreatedMarketDataSymbol = false,
                ProviderResults = []
            });
        _atomicOperation
            .Setup(x => x.ExecuteAsync(
                It.IsAny<Func<CancellationToken, Task<InvestmentTransactionDto>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<InvestmentTransactionDto>> operation, CancellationToken ct) => operation(ct));
        _transactionRepository
            .Setup(x => x.Add(It.IsAny<InvestmentTransaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((InvestmentTransaction transaction, CancellationToken _) => { transaction.EntryId = 88; return transaction; });
        _transactionRepository
            .Setup(x => x.Get(88, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvestmentTransaction
            {
                EntryId = 88,
                AssetListingId = 55,
                AssetListing = new AssetListing
                {
                    Id = 55,
                    Ticker = "VWCE",
                    ExchangeMic = null,
                    ExchangeName = "GF",
                    TradingCurrency = null,
                    MarketDataSymbols = []
                },
                Type = InvestmentTransactionType.Buy,
                Quantity = 3m,
                UnitPrice = 118.45m,
                Currency = "EUR",
                TradeDate = new DateOnly(2026, 2, 10)
            });

        var request = new CreateInvestmentTradeRequest(null, InvestmentTransactionTypeDto.Buy, 3m, 118.45m, "eur", new DateOnly(2026, 2, 10),
            ExternalInstrumentResultId: "incomplete-id");
        var result = await CreateService().AddOwnerAsync(request, 91, TestContext.Current.CancellationToken);

        Assert.Equal(88, result.Id);
        Assert.Equal(55, result.AssetListingId);
        Assert.Equal("EUR", result.Currency);
        Assert.Equal(118.45m, result.UnitPrice);
        Assert.False(result.AutomaticPricesAvailable);
    }

    [Fact]
    public async Task AddAsync_WhenKnownTradingCurrencyDoesNotMatchRequest_ThrowsCurrencyMismatch()
    {
        var instrument = new InstrumentDiscoveryResultDto
        {
            DisplayName = "CSPX",
            Ticker = "CSPX",
            ExchangeMic = "XLON",
            TradingCurrency = "USD",
            SecurityType = "ETF"
        };
        _searchService.Setup(x => x.ResolveExternalResultAsync("result", It.IsAny<CancellationToken>()))
            .ReturnsAsync(instrument);

        var request = new CreateInvestmentTradeRequest(null, InvestmentTransactionTypeDto.Buy, 1m, 100m, "PLN", new DateOnly(2026, 1, 1),
            ExternalInstrumentResultId: "result");

        var ex = await Assert.ThrowsAsync<InvestmentTransactionCommandException>(() =>
            CreateService().AddOwnerAsync(request, 91, TestContext.Current.CancellationToken));

        Assert.Equal("currency_mismatch", ex.Code);
        _importService.Verify(x => x.ValidateForTransactionAsync(It.IsAny<InstrumentDiscoveryResultDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddAsync_WhenTradingCurrencyUnknownAndRequestCurrencyInvalid_ThrowsInvalidCurrency()
    {
        var instrument = new InstrumentDiscoveryResultDto
        {
            DisplayName = "VWCE",
            Ticker = "VWCE",
            ExchangeMic = null,
            TradingCurrency = null
        };
        _searchService.Setup(x => x.ResolveExternalResultAsync("result", It.IsAny<CancellationToken>()))
            .ReturnsAsync(instrument);

        var request = new CreateInvestmentTradeRequest(null, InvestmentTransactionTypeDto.Buy, 1m, 100m, "ZZZ", new DateOnly(2026, 1, 1),
            ExternalInstrumentResultId: "result");

        var ex = await Assert.ThrowsAsync<InvestmentTransactionCommandException>(() =>
            CreateService().AddOwnerAsync(request, 91, TestContext.Current.CancellationToken));

        Assert.Equal("invalid_currency", ex.Code);
        _importService.Verify(x => x.ValidateForTransactionAsync(It.IsAny<InstrumentDiscoveryResultDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddAsync_WithExistingIncompleteListing_AllowsPredefinedCurrencyAndPreservesNullListingCurrency()
    {
        var existingIncomplete = new AssetListing
        {
            Id = 77,
            Ticker = "VWCE",
            ExchangeMic = null,
            ExchangeName = "GF",
            TradingCurrency = null,
            MarketDataSymbols = []
        };
        _listingRepository.Setup(x => x.Get(77, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingIncomplete);
        _atomicOperation
            .Setup(x => x.ExecuteAsync(
                It.IsAny<Func<CancellationToken, Task<InvestmentTransactionDto>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<InvestmentTransactionDto>> operation, CancellationToken ct) => operation(ct));
        _transactionRepository
            .Setup(x => x.Add(It.IsAny<InvestmentTransaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((InvestmentTransaction transaction, CancellationToken _) => { transaction.EntryId = 99; return transaction; });
        _transactionRepository
            .Setup(x => x.Get(99, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvestmentTransaction
            {
                EntryId = 99,
                AssetListingId = 77,
                AssetListing = existingIncomplete,
                Type = InvestmentTransactionType.Buy,
                Quantity = 2m,
                UnitPrice = 450m,
                Currency = "PLN",
                TradeDate = new DateOnly(2026, 3, 1)
            });

        var request = new CreateInvestmentTradeRequest(77, InvestmentTransactionTypeDto.Buy, 2m, 450m, "PLN", new DateOnly(2026, 3, 1));
        var result = await CreateService().AddOwnerAsync(request, 91, TestContext.Current.CancellationToken);

        Assert.Equal(99, result.Id);
        Assert.Equal("PLN", result.Currency);
        Assert.Null(existingIncomplete.TradingCurrency);
        Assert.False(result.AutomaticPricesAvailable);
    }

    [Fact]
    public async Task AddOwnerAsync_StampsTheCaller()
    {
        InvestmentTransaction? added = null;
        _listingRepository.Setup(x => x.Get(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AssetListing { Id = 42, Ticker = "VWCE", TradingCurrency = "EUR" });
        _atomicOperation
            .Setup(x => x.ExecuteAsync(
                It.IsAny<Func<CancellationToken, Task<InvestmentTransactionDto>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<InvestmentTransactionDto>> operation, CancellationToken ct) => operation(ct));
        _transactionRepository
            .Setup(x => x.Add(It.IsAny<InvestmentTransaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((InvestmentTransaction transaction, CancellationToken _) => { added = transaction; transaction.EntryId = 7; return transaction; });
        _transactionRepository
            .Setup(x => x.Get(7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => added);
        var service = CreateService();

        var result = await service.AddOwnerAsync(new CreateInvestmentTradeRequest(42, InvestmentTransactionTypeDto.Buy, 1m, 100m, "eur", new DateOnly(2026, 1, 1)), 91, TestContext.Current.CancellationToken);

        Assert.Equal(91, added!.UserId);
        Assert.Equal("EUR", added.Currency);
        Assert.Equal(91, result.UserId);
        _cacheInvalidator.Verify(x => x.InvalidateUser(91, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddOwnerAsync_AppliesTheSameCurrencyAndValidationRules()
    {
        _listingRepository.Setup(x => x.Get(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AssetListing { Id = 42, Ticker = "VWCE", TradingCurrency = "EUR" });
        var service = CreateService();

        var mismatch = await Assert.ThrowsAsync<InvestmentTransactionCommandException>(() => service.AddOwnerAsync(
            new CreateInvestmentTradeRequest(42, InvestmentTransactionTypeDto.Buy, 1m, 100m, "USD", new DateOnly(2026, 1, 1)), 91, TestContext.Current.CancellationToken));
        var invalid = await Assert.ThrowsAsync<InvestmentTransactionCommandException>(() => service.AddOwnerAsync(
            new CreateInvestmentTradeRequest(null, InvestmentTransactionTypeDto.Buy, 1m, 100m, "EUR", new DateOnly(2026, 1, 1)), 91, TestContext.Current.CancellationToken));

        Assert.Equal("currency_mismatch", mismatch.Code);
        Assert.Equal("instrument_source_invalid", invalid.Code);
        _transactionRepository.Verify(x => x.Add(It.IsAny<InvestmentTransaction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddOwnerBatchAsync_SavesTheValidTradesTogether_AndGivesTheErrorsOfASingleAdd()
    {
        AssetListing[] listings =
        [
            new() { Id = 42, Ticker = "VWCE", TradingCurrency = "EUR" },
            new() { Id = 43, Ticker = "ANY" }
        ];
        _listingRepository.Setup(x => x.Get(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long id, CancellationToken _) => listings.FirstOrDefault(x => x.Id == id));
        _listingRepository.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<long> ids, CancellationToken _) => [.. listings.Where(x => ids.Contains(x.Id))]);
        List<IReadOnlyCollection<InvestmentTransaction>> saves = [];
        _transactionRepository.Setup(x => x.Add(It.IsAny<IReadOnlyCollection<InvestmentTransaction>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyCollection<InvestmentTransaction> trades, CancellationToken _) => saves.Add(trades)).Returns(Task.CompletedTask);
        var valid = Trade(42, "eur");
        CreateInvestmentTradeRequest[] invalid =
            [Trade(42, "USD"), Trade(43, "ZZZ"), Trade(43, "ZZZ"), Trade(99, "EUR"), Trade(null, "EUR"), valid with { Quantity = 0m }];
        var service = CreateService();

        var errors = await service.AddOwnerBatchAsync([valid, .. invalid, Trade(43, "PLN")], 91, TestContext.Current.CancellationToken);

        Assert.Null(errors[0]);
        Assert.Null(errors[^1]);
        for (var index = 0; index < invalid.Length; index++)
        {
            var single = await Assert.ThrowsAsync<InvestmentTransactionCommandException>(
                () => service.AddOwnerAsync(invalid[index], 91, TestContext.Current.CancellationToken));
            var batched = Assert.IsType<InvestmentTransactionCommandException>(errors[index + 1]);
            Assert.Equal((single.Code, single.Message), (batched.Code, batched.Message));
        }

        var saved = Assert.Single(saves).ToList();
        Assert.Equal([(91L, 42L, "EUR"), (91L, 43L, "PLN")], saved.Select(x => (x.UserId, x.AssetListingId, x.Currency)));
        _listingRepository.Verify(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Once);
        _cacheInvalidator.Verify(x => x.InvalidateUser(91, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddOwnerBatchAsync_SavesTheOthers_WhenOneTradeIsRefused_AndNeverReusesAnEntity()
    {
        SetupListing();
        HashSet<InvestmentTransaction> attempted = new(ReferenceEqualityComparer.Instance);
        List<decimal> saved = [];
        _transactionRepository.Setup(x => x.Add(It.IsAny<IReadOnlyCollection<InvestmentTransaction>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyCollection<InvestmentTransaction> trades, CancellationToken _) =>
            {
                Assert.All(trades, trade => Assert.True(attempted.Add(trade)));
                if (trades.Any(x => x.Quantity == 5m)) throw new TransactionBatchRejectedException("refused", false, new InvalidOperationException());
                saved.AddRange(trades.Select(x => x.Quantity));
                return Task.CompletedTask;
            });

        var errors = await CreateService().AddOwnerBatchAsync(
            [.. Enumerable.Range(1, 9).Select(quantity => Trade(42, "EUR") with { Quantity = quantity })], 91, TestContext.Current.CancellationToken);

        Assert.Equal([1m, 2m, 3m, 4m, 6m, 7m, 8m, 9m], saved);
        var error = Assert.IsType<InvestmentTransactionCommandException>(Assert.Single(errors, x => x is not null));
        Assert.Same(error, errors[4]);
        Assert.Equal("The transaction could not be saved. No imported instrument data was kept.", error.Message);
    }

    [Fact]
    public async Task AddOwnerBatchAsync_CancelledAfterAPartWasSaved_StillInvalidatesTheCache()
    {
        SetupListing();
        using var cancellation = new CancellationTokenSource();
        _transactionRepository.Setup(x => x.Add(It.IsAny<IReadOnlyCollection<InvestmentTransaction>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            });

        await Assert.ThrowsAsync<OperationCanceledException>(() => CreateService().AddOwnerBatchAsync(
            [.. Enumerable.Repeat(Trade(42, "EUR"), 501)], 91, cancellation.Token));

        _transactionRepository.Verify(x => x.Add(It.IsAny<IReadOnlyCollection<InvestmentTransaction>>(), It.IsAny<CancellationToken>()), Times.Once);
        _cacheInvalidator.Verify(x => x.InvalidateUser(91, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task AddOwnerBatchAsync_WhenTheCommitIsUnconfirmed_SaysSoAndInvalidatesTheCache()
    {
        SetupListing();
        _transactionRepository.Setup(x => x.Add(It.IsAny<IReadOnlyCollection<InvestmentTransaction>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        var errors = await CreateService().AddOwnerBatchAsync([Trade(42, "EUR"), Trade(42, "EUR")], 91, TestContext.Current.CancellationToken);

        Assert.All(errors, x => Assert.Equal(InvestmentTransactionCommandException.SaveUnconfirmedCode, Assert.IsType<InvestmentTransactionCommandException>(x).Code));
        _transactionRepository.Verify(x => x.Add(It.IsAny<IReadOnlyCollection<InvestmentTransaction>>(), It.IsAny<CancellationToken>()), Times.Once);
        _cacheInvalidator.Verify(x => x.InvalidateUser(91, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task AddOwnerBatchAsync_WhenTheCacheTimesOut_TheTradesStaySaved()
    {
        SetupListing();
        _cacheInvalidator.Setup(x => x.InvalidateUser(91, It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());

        var errors = await CreateService().AddOwnerBatchAsync([Trade(42, "EUR")], 91, TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(errors));
    }

    [Fact]
    public async Task AddOwnerBatchAsync_AFailedCurrencyLookup_FailsOnlyTheTradesThatNeedIt()
    {
        SetupListingWithoutCurrency();
        _currencyRepository.Setup(x => x.GetByCode("ZZZ", It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

        var errors = await CreateService().AddOwnerBatchAsync(
            [Trade(42, "EUR"), Trade(43, "ZZZ"), Trade(43, "PLN"), Trade(43, "ZZZ")], 91, TestContext.Current.CancellationToken);

        Assert.Equal([null, typeof(TimeoutException), null, typeof(TimeoutException)], errors.Select(x => x?.GetType()));
        _currencyRepository.Verify(x => x.GetByCode("ZZZ", It.IsAny<CancellationToken>()), Times.Once);
        _transactionRepository.Verify(x => x.Add(It.Is<IReadOnlyCollection<InvestmentTransaction>>(trades => trades.Count == 2), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddOwnerBatchAsync_CancelledDuringTheCurrencyLookup_Stops()
    {
        SetupListingWithoutCurrency();
        using var cancellation = new CancellationTokenSource();
        _currencyRepository.Setup(x => x.GetByCode("ZZZ", It.IsAny<CancellationToken>())).Returns(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => CreateService().AddOwnerBatchAsync([Trade(43, "ZZZ"), Trade(42, "EUR")], 91, cancellation.Token));

        Assert.Empty(_transactionRepository.Invocations);
    }

    private void SetupListingWithoutCurrency() =>
        _listingRepository.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new AssetListing { Id = 42, Ticker = "VWCE", TradingCurrency = "EUR" }, new AssetListing { Id = 43, Ticker = "ANY" }]);

    private void SetupListing() =>
        _listingRepository.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new AssetListing { Id = 42, Ticker = "VWCE", TradingCurrency = "EUR" }]);

    private static CreateInvestmentTradeRequest Trade(long? listingId, string currency) =>
        new(listingId, InvestmentTransactionTypeDto.Buy, 1m, 100m, currency, new DateOnly(2026, 1, 1));

    private InvestmentTransactionService CreateService() => new(
        _listingRepository.Object,
        _transactionRepository.Object,
        _searchService.Object,
        _importService.Object,
        _atomicOperation.Object,
        _cacheInvalidator.Object,
        _currencyRepository.Object,
        _logger);
}
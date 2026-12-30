using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.FeeDrag.Dtos;
using FinanceManager.Domain.Portfolio.FeeDrag.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.MoneyFlow.Controllers;

[Route("api/[controller]")]
[Authorize]
[ApiController]
[Tags("Financial Analysis")]
public class AssetsController(
    IAssetsService assetsService,
    IInvestmentPaycheckEstimatorService investmentPaycheckEstimatorService,
    IFeeDragService feeDragService,
    ICurrencyRepository currencyRepository,
    IInvestmentAppreciationService investmentAppreciationService,
    IMoneyWeightedReturnService moneyWeightedReturnService,
    ITimeWeightedReturnService timeWeightedReturnService,
    IPortfolioReturnAttributionService portfolioReturnAttributionService) : ControllerBase
{
    [HttpGet("HasAssets/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    public async Task<IActionResult> HasAssets(int userId, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await assetsService.HasAssets(userId)) : Forbid();

    [HttpGet("GetEndAssetsPerPosition/{userId:int}/{currencyId:int}/{asOfDate:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NameValueResult>))]
    public async Task<IActionResult> GetEndAssetsPerPosition(int userId, int currencyId, DateTime asOfDate, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await assetsService.GetEndAssetsPerPosition(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), asOfDate).ToListAsync(cancellationToken)) : Forbid();

    [HttpGet("GetEndAssetsPerType/{userId:int}/{currencyId:int}/{asOfDate:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NameValueResult>))]
    public async Task<IActionResult> GetEndAssetsPerType(int userId, int currencyId, DateTime asOfDate, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await assetsService.GetEndAssetsPerType(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), asOfDate).ToListAsync(cancellationToken)) : Forbid();

    [HttpGet("GetAssetsTimeSeries/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetAssetsTimeSeries(int userId, int currencyId, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await assetsService.GetAssetsTimeSeries(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), start, end)) : Forbid();

    [HttpGet("GetAssetsTimeSeries/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}/{investmentType}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetAssetsTimeSeries(int userId, int currencyId, DateTime start, DateTime end, InvestmentType investmentType, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await assetsService.GetAssetsTimeSeries(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), start, end, investmentType)) : Forbid();

    [HttpGet("GetMoneyWeightedReturn/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(MoneyWeightedReturnResult))]
    public async Task<IActionResult> GetMoneyWeightedReturn(int userId, int currencyId, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)
            ? Ok(await moneyWeightedReturnService.GetAsync(
                userId,
                await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken),
                start,
                end,
                cancellationToken))
            : Forbid();

    [HttpGet("GetTimeWeightedReturn/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(TimeWeightedReturnResult))]
    public async Task<IActionResult> GetTimeWeightedReturn(int userId, int currencyId, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)
            ? Ok(await timeWeightedReturnService.GetAsync(
                userId,
                await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken),
                start,
                end,
                cancellationToken))
            : Forbid();

    [HttpGet("GetReturnAttribution/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PortfolioReturnAttributionResult))]
    public async Task<IActionResult> GetReturnAttribution(int userId, int currencyId, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)
            ? Ok(await portfolioReturnAttributionService.GetAsync(
                userId,
                await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken),
                start,
                end,
                cancellationToken))
            : Forbid();

    [HttpGet("GetInvestmentPaycheckEstimate/{userId:int}/{currencyId:int}/{asOfDate:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(InvestmentPaycheckEstimate))]
    public async Task<IActionResult> GetInvestmentPaycheckEstimate(int userId, int currencyId, DateTime asOfDate, [FromQuery] decimal withdrawalRate = 0.05m, [FromQuery] int salaryMonths = 3, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await investmentPaycheckEstimatorService.GetEstimate(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), asOfDate, withdrawalRate, salaryMonths)) : Forbid();

    [HttpGet("GetFeeDragAnalysis/{userId:int}/{currencyId:int}/{asOfDate:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FeeDragAnalysisResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetFeeDragAnalysis(
        int userId,
        int currencyId,
        DateTime asOfDate,
        [FromQuery] decimal assumedAnnualReturnRate = 0.07m,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId))
            return Forbid();

        if (assumedAnnualReturnRate is < IFeeDragService.MinimumReturnRate or > IFeeDragService.MaximumReturnRate)
            return BadRequest("The assumed annual return rate must be between -10% and 10%.");

        var currency = await currencyRepository.GetCurrency(currencyId, cancellationToken);
        if (currency is null)
            return NotFound("Currency not found.");

        return Ok(await feeDragService.GetAnalysisAsync(
            userId,
            currency,
            asOfDate,
            assumedAnnualReturnRate,
            cancellationToken));
    }

    [HttpGet("GetUnrealizedGainLossPerGroup/{userId:int}/{currencyId:int}/{asOfDate:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<UnrealizedGainLossResult>))]
    public async Task<IActionResult> GetUnrealizedGainLossPerGroup(int userId, int currencyId, DateTime asOfDate, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await assetsService.GetUnrealizedGainLossPerGroup(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), asOfDate)) : Forbid();

    [HttpGet("GetInvestmentGainLoss/{userId:int}/{currencyId:int}/{asOfDate:DateTime}")]
    [ProducesResponseType<UnrealizedGainLossResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetInvestmentGainLoss(int userId, int currencyId, DateTime asOfDate, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        var currency = await currencyRepository.GetCurrency(currencyId, cancellationToken);
        if (currency is null) return NotFound("Currency not found.");
        var result = await investmentAppreciationService.GetForUserAsync(userId, currency, asOfDate, cancellationToken);
        return result is null ? NoContent() : Ok(result);
    }

    [HttpGet("GetAssetAppreciation/{userId:int}")]
    [ProducesResponseType<List<AssetAppreciationGroupDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAssetAppreciation(int userId, [FromQuery] TransactionKind? kind, [FromQuery] DateTime? asOf,
        [FromQuery] string[] currencies, [FromServices] IAssetAppreciationService appreciationService,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        if (kind is not (TransactionKind.Bond or TransactionKind.Investment) || asOf is not DateTime end || end == default)
            return BadRequest("Supply Bonds or Investments and an as-of date.");
        if (currencies.Length > 100 || currencies.Any(code => code?.Trim() is not { Length: 3 } value || !value.All(char.IsAsciiLetter)))
            return BadRequest("Select up to 100 three-letter currency codes.");

        var selected = currencies.Select(code => code.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = await appreciationService.GetByCurrencyAsync(userId, kind.Value, end, selected, cancellationToken);
        return Ok(groups.Select(g => new AssetAppreciationGroupDto(g.Currency, g.CapitalValue, g.CurrentValue,
            g.ValuedPositions, g.UnavailablePositions, g.UnpricedPositions)
        { MissingBondNames = g.MissingBondNames }).ToList());
    }

    [HttpGet("GetUnrealizedGainLossPerInstrument/{userId:int}/{currencyId:int}/{asOfDate:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<UnrealizedGainLossInstrumentResult>))]
    public async Task<IActionResult> GetUnrealizedGainLossPerInstrument(int userId, int currencyId, DateTime asOfDate, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId) ? Ok(await assetsService.GetUnrealizedGainLossPerInstrument(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), asOfDate)) : Forbid();
}
using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Application.MoneyFlow.InvestmentRate;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.MoneyFlow.Controllers;

[Authorize]
[Route("api/[controller]")]
[ApiController]
[Tags("Financial Analysis")]
public class MoneyFlowController(INetWorthService netWorthService, ILabelsValueService labelsValueService,
    IInvestmentRateService investmentRateService, ISavingsRateService savingsRateService, IBalanceService balanceService, ICurrencyRepository currencyRepository) : ControllerBase
{
    [HttpGet("GetNetWorth/{userId:int}/{currencyId:int}/{date:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(decimal))]
    public async Task<IActionResult> GetNetWorth(int userId, int currencyId, DateTime date, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        var point = await netWorthService.GetNetWorthPoint(userId, currency, date);
        WriteMissingBonds(point.MissingBonds);
        return Ok(point.Value);
    }

    [HttpGet("GetNetWorth/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Dictionary<DateTime, decimal>))]
    public async Task<IActionResult> GetNetWorth(int userId, int currencyId, DateTime start, DateTime end, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        var series = await netWorthService.GetNetWorthSeries(userId, currency, start, end, cancellationToken: cancellationToken);
        WriteMissingBonds(series.SelectMany(point => point.MissingBonds));
        return Ok(series.ToDictionary(point => point.DateTime, point => point.Value));
    }

    private void WriteMissingBonds(IEnumerable<string> missingBonds)
    {
        var encoded = string.Join(", ", missingBonds.Distinct().Order(StringComparer.Ordinal).Select(Uri.EscapeDataString));
        if (encoded.Length > 0) Response.Headers[MoneyFlowHeaders.MissingBonds] = encoded;
    }

    [HttpGet("GetNetWorthSeries/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}")]
    [ProducesResponseType<List<TimeSeriesModel>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetNetWorthSeries(int userId, int currencyId, DateTime start, DateTime end, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase);
        var series = await netWorthService.GetNetWorthSeries(userId, currency, start, end, skipped, cancellationToken);
        WriteSkippedCurrencies(skipped);
        return Ok(series);
    }

    [HttpGet("GetInflow/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}/{step:long?}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetInflow(int userId, int currencyId, DateTime start, DateTime end, long? step = null, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();

        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        return Ok(await balanceService.GetInflow(userId, currency, start, end));
    }

    [HttpGet("GetOutflow/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}/{step:long?}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetOutflow(int userId, int currencyId, DateTime start, DateTime end, long? step = null, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();

        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        return Ok(await balanceService.GetOutflow(userId, currency, start, end));
    }

    [HttpGet("GetNetCashFlow/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}/{step:long?}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetNetCashFlow(int userId, int currencyId, DateTime start, DateTime end, long? step = null, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();

        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        HashSet<string> skippedCurrencies = new(StringComparer.OrdinalIgnoreCase);
        var series = await balanceService.GetNetCashFlow(userId, currency, start, end, skippedCurrencies);
        WriteSkippedCurrencies(skippedCurrencies);
        return Ok(series);
    }

    private void WriteSkippedCurrencies(IEnumerable<string> skippedCurrencies)
    {
        var codes = skippedCurrencies.Where(code => code.Length > 0 && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '.'))
            .Order(StringComparer.OrdinalIgnoreCase);
        var header = string.Join(", ", codes);
        if (header.Length > 0) Response.Headers[MoneyFlowHeaders.SkippedCurrencies] = header;
    }

    [HttpGet("GetCapital/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}/{step:long?}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetCapital(int userId, int currencyId, DateTime start, DateTime end, long? step = null, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();

        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        return Ok(await balanceService.GetCapital(userId, currency, start, end));
    }

    [HttpGet("GetClosingBalance/{userId:int}/{currencyId:int}/{start:DateTime}/{end:DateTime}/{step:long?}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<TimeSeriesModel>))]
    public async Task<IActionResult> GetClosingBalance(int userId, int currencyId, DateTime start, DateTime end, long? step = null, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();

        var currency = await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken);
        HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase);
        var series = await balanceService.GetClosingBalance(userId, currency, start, end, skipped, cancellationToken);
        WriteSkippedCurrencies(skipped);
        return Ok(series);
    }

    [HttpGet("GetLabelsValue")]
    [ProducesResponseType<List<LabelSpending>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLabelsValue([FromServices] IUserRepository users, int userId, DateTime end,
        int? currencyId = null, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        var currency = await LabelCurrency(users, userId, currencyId, cancellationToken);
        if (currency is null) return BadRequest();
        HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase);
        var rows = await labelsValueService.GetLabelsValue(userId, currency, end, skipped, cancellationToken);
        WriteSkippedCurrencies(skipped);
        return Ok(rows);
    }

    [HttpGet("GetLabelPayments")]
    [ProducesResponseType<List<LabelPayment>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLabelPayments(int userId, DateTime end, int currencyId, int? labelId,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        var currency = await currencyRepository.GetCurrency(currencyId, cancellationToken);
        if (currency is null) return BadRequest();
        return Ok(await labelsValueService.GetLabelPayments(userId, currency, end, labelId, cancellationToken));
    }

    private async Task<Currency?> LabelCurrency(IUserRepository users, int userId, int? currencyId, CancellationToken ct)
    {
        if (currencyId is int id) return await currencyRepository.GetCurrency(id, ct);
        var user = await users.GetUser(userId);
        return user is null ? DefaultCurrency.PLN : await currencyRepository.GetCurrency(user.PreferredCurrencyId, ct) ?? DefaultCurrency.PLN;
    }

    [HttpGet("GetMonthlyInvesting")]
    [ProducesResponseType<MonthlyInvesting>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMonthlyInvesting(int userId, int currencyId,
        [FromServices] MonthlyInvestingService service, CancellationToken cancellationToken)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        var currency = await currencyRepository.GetCurrency(currencyId, cancellationToken);
        if (currency is null) return NotFound();
        return Ok(await service.GetAsync(userId, currency, DateTime.UtcNow, cancellationToken));
    }

    [HttpGet("GetInvestmentRate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<InvestmentRate>))]
    public async Task<IActionResult> GetInvestmentRate([FromQuery] int userId, [FromQuery] int currencyId, [FromQuery] DateTime start, [FromQuery] DateTime end, [FromQuery] long? step = null, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)
            ? Ok(await investmentRateService.GetInvestmentRate(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), start, end, cancellationToken).ToListAsync(cancellationToken))
            : Forbid();

    [HttpGet("GetMonthlyInvestmentRate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<InvestmentRate>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMonthlyInvestmentRate([FromQuery] int userId, [FromQuery] int currencyId, [FromQuery] DateTime start, [FromQuery] DateTime end, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        if (!IsValidMonthlyRateRange(start, end))
            return BadRequest("Provide a date range covering at most 12 calendar months.");
        var currency = await currencyRepository.GetCurrency(currencyId, cancellationToken);
        if (currency is null) return NotFound();
        return Ok(await investmentRateService.GetMonthlyInvestmentRates(userId, currency, start, end, cancellationToken));
    }

    [HttpGet("GetSavingsRate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<SavingsRate>))]
    public async Task<IActionResult> GetSavingsRate([FromQuery] int userId, [FromQuery] int currencyId, [FromQuery] DateTime start, [FromQuery] DateTime end, CancellationToken cancellationToken = default) =>
        ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)
            ? Ok(await savingsRateService.GetSavingsRate(userId, await currencyRepository.GetCurrencies(cancellationToken).SingleAsync(x => x.Id == currencyId, cancellationToken), start, end, cancellationToken).ToListAsync(cancellationToken))
            : Forbid();

    [HttpGet("GetMonthlySavingsRate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<SavingsRate>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMonthlySavingsRate([FromQuery] int userId, [FromQuery] int currencyId, [FromQuery] DateTime start, [FromQuery] DateTime end, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAuthenticatedUser(User, userId)) return Forbid();
        if (!IsValidMonthlyRateRange(start, end))
            return BadRequest("Provide a date range covering at most 12 calendar months.");
        var currency = await currencyRepository.GetCurrency(currencyId, cancellationToken);
        if (currency is null) return NotFound();
        return Ok(await savingsRateService.GetMonthlySavingsRates(userId, currency, start, end, cancellationToken));
    }

    private static bool IsValidMonthlyRateRange(DateTime start, DateTime end) =>
        start != default && start <= end && end.Date < DateTime.MaxValue.Date
        && (end.Year - start.Year) * 12 + end.Month - start.Month < 12;
}
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Administration.Monitoring;
using FinanceManager.Domain.Administration.Users;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Shared.Charting;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;

namespace FinanceManager.Application.Administration.Users;

public class AdministrationUsersService(ICashTransactionReader cashTransactionReader, IBondTransactionReader bondTransactionReader, IUserRepository userRepository,
    IActiveUsersRepository activeUsersRepository, IUserPlanVerifier userPlanVerifier,
    ICurrencyRepository currencyRepository, ICurrencyExchangeService currencyExchangeService,
    IBondDetailsRepository bondDetailsRepository, IInvestmentValuationService investmentValuationService) : IAdministrationUsersService
{
    public async IAsyncEnumerable<ChartEntryModel> GetDailyActiveUsers()
    {
        var end = DateTime.UtcNow.AddDays(1).Date.AddTicks(-1);
        var start = end.AddDays(-31);
        var activeUsers = await activeUsersRepository.GetActiveUsersCount(DateOnly.FromDateTime(start), DateOnly.FromDateTime(end));

        for (DateTime i = start; i <= end; i = i.AddDays(1))
        {
            var usersCreatedAtDate = activeUsers.Where(x => x.Item1 == DateOnly.FromDateTime(i));
            ChartEntryModel value = new(i, 0);

            if (usersCreatedAtDate is not null && usersCreatedAtDate.Any())
                value.Value = usersCreatedAtDate.First().Item2;

            yield return value;
        }
    }
    public async IAsyncEnumerable<ChartEntryModel> GetNewUsersDaily()
    {
        var end = DateTime.UtcNow.AddDays(1).Date.AddTicks(-1);
        var start = end.AddDays(-31);
        var users = await userRepository.GetUsers(start, end).ToListAsync();

        for (DateTime i = start; i <= end; i = i.AddDays(1))
            yield return new(i, users.Count(x => x.CreationDate.Date == i.Date));
    }
    public async Task<decimal?> GetTotalTrackedMoney(CancellationToken cancellationToken = default) =>
        (await GetTrackedMoneySummary(cancellationToken)).Amount;

    public async Task<TrackedMoneySummary> GetTrackedMoneySummary(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var pln = await currencyRepository.GetByCode("PLN", cancellationToken)
            ?? throw new InvalidOperationException("PLN currency is required to value tracked money.");
        var bondDetails = await bondDetailsRepository.GetAllAsync(cancellationToken).ToDictionaryAsync(x => x.Id, cancellationToken: cancellationToken);
        var currencies = new Dictionary<int, Currency>();
        decimal total = 0;
        HashSet<string> missingBonds = [];

        // Queries share a scoped DbContext, so enumerate users sequentially. Each user's pooled positions
        // (entries linked to an account or not) are valued as of the same instant.
        var userIds = await userRepository.GetUserIdsWithFinancialEntries(cancellationToken);
        foreach (var userId in userIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var position in (await cashTransactionReader.GetPositions(userId, now, cancellationToken)).Where(p => p.Value != 0))
            {
                if (!currencies.TryGetValue(position.PartitionId, out var currency))
                {
                    currency = await currencyRepository.GetCurrency(position.PartitionId, cancellationToken)
                        ?? throw new InvalidOperationException($"Currency {position.PartitionId} is required to value tracked cash.");
                    currencies.Add(position.PartitionId, currency);
                }
                total += await ConvertToPln(position.Value, currency);
            }

            foreach (var position in (await bondTransactionReader.GetPositions(userId, now, cancellationToken)).Where(p => p.Value != 0))
            {
                if (!bondDetails.TryGetValue(position.PartitionId, out var details))
                    throw new InvalidOperationException($"Bond valuation requires details for bond id {position.PartitionId}.");
                if (PooledBondValuation.TryValueWithDetails(position, DateOnly.FromDateTime(now), details, out var value))
                    total += await ConvertToPln(value, details.Currency);
                else
                    missingBonds.Add(details.Name);
            }

            total += (await investmentValuationService.GetUserValueByListingAsync(userId, pln, now, cancellationToken)).Values.Sum();
        }
        return new(total, [.. missingBonds.Order(StringComparer.Ordinal)]);

        async Task<decimal> ConvertToPln(decimal value, Currency currency)
        {
            if (value == 0 || string.Equals(currency.ShortName, "PLN", StringComparison.OrdinalIgnoreCase)) return value;
            var rate = await currencyExchangeService.GetExchangeRateAsync(currency, pln, now, cancellationToken);
            if (rate is not decimal usableRate || usableRate <= 0)
                throw new InvalidOperationException($"No exchange rate from {currency.ShortName} to PLN is available.");
            return value * usableRate;
        }
    }
    public async IAsyncEnumerable<UserDetails> GetUsers(int recordIndex, int recordsCount)
    {
        var users = await userRepository.GetUsers(recordIndex, recordsCount).ToListAsync();
        if (users.Count == 0) yield break;

        var userIds = users.Select(x => x.UserId).ToList();
        var usedCapacities = await userPlanVerifier.GetUsedRecordsCapacity(userIds);
        var lastLoginTimes = await activeUsersRepository.GetLastLoginTimes(userIds);

        foreach (var user in users)
        {
            yield return new()
            {
                UserId = user.UserId,
                Login = user.Login,
                PricingLevel = user.PricingLevel,
                UserRole = user.UserRole,
                RecordCapacity = new RecordCapacity()
                {
                    UsedCapacity = usedCapacities.TryGetValue(user.UserId, out var used) ? used : 0,
                    TotalCapacity = PricingProvider.GetMaxAllowedEntries(user.PricingLevel)
                },
                LastLoggedAt = lastLoginTimes.TryGetValue(user.UserId, out var lastLogin) ? lastLogin : null
            };
        }
    }
    public Task<int> GetUsersCount() => userRepository.GetUsersCount();
}
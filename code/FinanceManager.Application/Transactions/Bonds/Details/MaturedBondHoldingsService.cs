using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using System.Globalization;

namespace FinanceManager.Application.Transactions.Bonds.Details;

/// <summary>Redemption hints use the owner's current position, independent of the dates and filters on the feed.</summary>
public sealed class MaturedBondHoldingsService(
    IBondTransactionReader reader,
    IBondDetailsRepository definitions,
    IDateTimeProvider clock)
{
    public async Task<IReadOnlyList<MaturedBondHoldingDto>> GetAsync(int ownerId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var held = (await reader.GetPositions(ownerId, now, cancellationToken))
            .Where(position => position.Value > 0m)
            .ToDictionary(position => position.PartitionId, position => position.Value);
        if (held.Count == 0) return [];

        var bonds = await definitions.GetByIdsAsync(held.Keys, cancellationToken);
        List<MaturedBondHoldingDto> result = [];
        foreach (var bond in bonds)
        {
            if (MaturityDate(bond) is DateOnly maturity && maturity <= today)
                result.Add(new(bond.Id, bond.Name, held[bond.Id], maturity));
        }

        return [.. result.OrderBy(x => x.MaturityDate).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.BondDetailsId)];
    }

    // EndEmissionDate can be years before the last interest period. An incomplete schedule cannot prove maturity.
    private static DateOnly? MaturityDate(BondDetails bond)
    {
        DateOnly? last = null;
        foreach (var method in bond.CalculationMethods)
        {
            if (method.DateOperator != DateOperator.UntilDate ||
                !DateOnly.TryParseExact(method.DateValue, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
                return null;

            if (last is null || end > last) last = end;
        }
        return last;
    }
}
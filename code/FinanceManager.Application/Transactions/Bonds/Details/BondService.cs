using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Services;
using System.Globalization;

namespace FinanceManager.Application.Transactions.Bonds.Details;

public class BondService(IBondDetailsRepository bondDetailsRepository) : IBondService
{
    public Task<BondDetails?> AddCalculationMethodAsync(int bondDetailsId, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default) =>
        bondDetailsRepository.InOneStepAsync<BondDetails?>(async () =>
        {
            var bond = await bondDetailsRepository.GetByIdAsync(bondDetailsId, cancellationToken);
            if (bond is null) return null;

            EnsureOwnLastDay(bond.CalculationMethods, calculationMethod);
            bond.CalculationMethods.Add(calculationMethod with { Id = 0, BondDetails = bond });

            return await SaveAsync(bond, cancellationToken);
        }, cancellationToken);

    public Task<BondDetails?> UpdateCalculationMethodAsync(int bondDetailsId, int calculationMethodId, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default) =>
        bondDetailsRepository.InOneStepAsync<BondDetails?>(async () =>
        {
            var bond = await bondDetailsRepository.GetByIdAsync(bondDetailsId, cancellationToken);
            if (bond?.CalculationMethods.Find(method => method.Id == calculationMethodId) is not BondCalculationMethod stored) return null;

            EnsureOwnLastDay(bond.CalculationMethods.Where(method => method != stored), calculationMethod);
            stored.DateOperator = calculationMethod.DateOperator;
            stored.DateValue = calculationMethod.DateValue;
            stored.Rate = calculationMethod.Rate;

            return await SaveAsync(bond, cancellationToken);
        }, cancellationToken);

    public Task<BondDetails?> RemoveCalculationMethodAsync(int bondDetailsId, int calculationMethodId, CancellationToken cancellationToken = default) =>
        bondDetailsRepository.InOneStepAsync<BondDetails?>(async () =>
        {
            var bond = await bondDetailsRepository.GetByIdAsync(bondDetailsId, cancellationToken);
            if (bond?.CalculationMethods.Find(method => method.Id == calculationMethodId) is not BondCalculationMethod stored) return null;

            // Without a rate the bond cannot be valued for the people who hold it.
            if (bond.CalculationMethods.Count == 1) throw new BondChangeRefusedException("A bond needs at least one rate.");
            bond.CalculationMethods.Remove(stored);

            return await SaveAsync(bond, cancellationToken);
        }, cancellationToken);

    public Task<bool> DeleteAsync(int bondDetailsId, CancellationToken cancellationToken = default) =>
        bondDetailsRepository.InOneStepAsync(async () =>
        {
            // No foreign key protects the transactions: they would lose the name and the value of the bond.
            if (await bondDetailsRepository.HasTransactionsAsync(bondDetailsId, cancellationToken))
                throw new BondChangeRefusedException("This bond has transactions, so it can't be deleted.");

            return await bondDetailsRepository.DeleteAsync(bondDetailsId, cancellationToken);
        }, cancellationToken);

    private static void EnsureOwnLastDay(IEnumerable<BondCalculationMethod> others, BondCalculationMethod calculationMethod)
    {
        if (calculationMethod.GetLastDay() is DateOnly lastDay && others.Any(method => method.GetLastDay() == lastDay))
            throw new BondChangeRefusedException($"Another rate already ends on {lastDay.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.");
    }

    private async Task<BondDetails?> SaveAsync(BondDetails bond, CancellationToken cancellationToken) =>
        await bondDetailsRepository.UpdateAsync(bond, cancellationToken) ? bond : null;
}
using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Services;
using System.Globalization;

namespace FinanceManager.Application.Transactions.Bonds.Details;

public class BondService(IBondDetailsRepository bondDetailsRepository) : IBondService
{
    public Task<BondDetails?> UpdateDetailsAsync(UpdateBondDetails details, string version, CancellationToken cancellationToken = default) =>
        ChangeAsync(details.Id, version, bond =>
        {
            bond.Name = details.NameToUpdate;
            bond.Issuer = details.IssuerToUpdate;
            bond.UnitValue = details.UnitValueToUpdate;
            return true;
        }, cancellationToken);

    public Task<BondDetails?> AddCalculationMethodAsync(int bondDetailsId, string version, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default) =>
        ChangeAsync(bondDetailsId, version, bond =>
        {
            EnsureOwnLastDay(bond.CalculationMethods, calculationMethod);
            bond.CalculationMethods.Add(calculationMethod with { Id = 0, BondDetails = bond });
            return true;
        }, cancellationToken);

    public Task<BondDetails?> UpdateCalculationMethodAsync(int bondDetailsId, string version, int calculationMethodId, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default) =>
        ChangeAsync(bondDetailsId, version, bond =>
        {
            if (bond.CalculationMethods.Find(method => method.Id == calculationMethodId) is not BondCalculationMethod stored) return false;

            EnsureOwnLastDay(bond.CalculationMethods.Where(method => method != stored), calculationMethod);
            stored.DateOperator = calculationMethod.DateOperator;
            stored.DateValue = calculationMethod.DateValue;
            stored.Rate = calculationMethod.Rate;
            return true;
        }, cancellationToken);

    public Task<BondDetails?> RemoveCalculationMethodAsync(int bondDetailsId, string version, int calculationMethodId, CancellationToken cancellationToken = default) =>
        ChangeAsync(bondDetailsId, version, bond =>
        {
            if (bond.CalculationMethods.Find(method => method.Id == calculationMethodId) is not BondCalculationMethod stored) return false;

            // Without a rate the bond cannot be valued for the people who hold it.
            if (bond.CalculationMethods.Count == 1) throw new BondChangeRefusedException("A bond needs at least one rate.");
            return bond.CalculationMethods.Remove(stored);
        }, cancellationToken);

    public Task<bool> DeleteAsync(int bondDetailsId, string version, CancellationToken cancellationToken = default) =>
        bondDetailsRepository.InOneStepAsync(async () =>
        {
            if (await FindAsync(bondDetailsId, version, cancellationToken) is null) return false;

            // No foreign key protects the transactions: they would lose the name and the value of the bond.
            if (await bondDetailsRepository.HasTransactionsAsync(bondDetailsId, cancellationToken))
                throw new BondChangeRefusedException("This bond has transactions, so it can't be deleted.");

            return await bondDetailsRepository.DeleteAsync(bondDetailsId, cancellationToken);
        }, cancellationToken);

    // The change answers false when what it is about does not exist.
    private Task<BondDetails?> ChangeAsync(int id, string version, Func<BondDetails, bool> change, CancellationToken cancellationToken) =>
        bondDetailsRepository.InOneStepAsync<BondDetails?>(async () =>
            await FindAsync(id, version, cancellationToken) is BondDetails bond && change(bond) && await bondDetailsRepository.UpdateAsync(bond, cancellationToken) ? bond : null,
            cancellationToken);

    private async Task<BondDetails?> FindAsync(int id, string version, CancellationToken cancellationToken)
    {
        var bond = await bondDetailsRepository.GetByIdAsync(id, cancellationToken);
        return bond is null || bond.Version == version ? bond : throw new BondChangeRefusedException("This bond was changed in the meantime. Check it and try again.");
    }

    private static void EnsureOwnLastDay(IEnumerable<BondCalculationMethod> others, BondCalculationMethod calculationMethod)
    {
        if (calculationMethod.GetLastDay() is DateOnly lastDay && others.Any(method => method.GetLastDay() == lastDay))
            throw new BondChangeRefusedException($"Another rate already ends on {lastDay.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.");
    }
}
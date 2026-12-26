using FinanceManager.Application.Labels.Changes;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Features.Labels.Repositories;
using FinanceManager.Infrastructure.Features.TransactionRules.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Shared.Persistence;
using FinanceManager.Tests.Integration.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using Database = FinanceManager.Tests.Integration.Features.Labels.Changes.LabelRenameTests.Database;

namespace FinanceManager.Tests.Integration.Features.Labels.Changes;

/// <summary>Two administrators change labels at once: the second change waits, then sees what the first has stored.</summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class ConcurrentLabelChangeTests
{
    private const string _kind = FinancialLabelClassificationCatalog.SpendingNecessityKind;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task OverlappingChanges_KeepASalaryLabel_AndTheNewerValue(string provider)
    {
        await using var database = await Database.Create(provider, Ct);

        // An older database with two Salary labels: each change alone is allowed, both are not.
        foreach (var removes in new[] { false, true })
        {
            var one = await database.AddLabel("Salary", Ct);
            var other = await database.AddLabel("salary", Ct);
            Func<LabelChangeService, int, Task<LabelChangeResult>> change = removes
                ? (service, id) => service.Delete(id, Ct)
                : (service, id) => service.Rename(id, $"Income {id}", cancellationToken: Ct);

            var (first, second) = await Overlap(database, service => change(service, one), service => change(service, other));

            Assert.Equal(LabelChangeOutcome.Saved, first.Outcome);
            Assert.Equal(LabelChangeOutcome.LastSalaryLabel, second.Outcome);
            await using var context = database.NewContext();
            Assert.Equal("salary", (await context.FinancialLabels.SingleAsync(x => x.Id == other, Ct)).Name);
            context.FinancialLabels.RemoveRange(context.FinancialLabels);
            await context.SaveChangesAsync(Ct);
        }

        // An Undo that overlaps a newer change of the same value.
        var label = await database.AddLabel("Novels", Ct);
        var (renamed, renameBack) = await Overlap(database,
            service => service.Rename(label, "Stories", cancellationToken: Ct),
            service => service.Rename(label, "Books", "Novels", Ct));
        Assert.Equal(LabelChangeOutcome.Saved, renamed.Outcome);
        Assert.Equal(LabelChangeOutcome.ChangedMeanwhile, renameBack.Outcome);
        Assert.Equal("Stories", await database.LabelName(label, Ct));

        await using (var context = database.NewContext())
            Assert.Equal(LabelChangeOutcome.Saved, (await Service(context).Classify(label, _kind, "Want", cancellationToken: Ct)).Outcome);
        var (changed, changeBack) = await Overlap(database,
            service => service.Classify(label, _kind, "Investment", cancellationToken: Ct),
            service => service.Classify(label, _kind, "Essential", "Want", Ct));
        Assert.Equal(LabelChangeOutcome.Saved, changed.Outcome);
        Assert.Equal(LabelChangeOutcome.ChangedMeanwhile, changeBack.Outcome);
    }

    [Fact]
    public async Task Removal_WhileACashEntryGetsTheLabel_Succeeds()
    {
        await using var database = await Database.Create("PostgreSql", Ct);
        var labelId = await database.AddLabel("Hobbies", Ct);
        await using var labelling = database.NewContext();
        var entry = new CashEntry(0, DateTime.UtcNow, -10) { UserId = database.UserIds[0], CurrencyId = DefaultCurrency.PLN.Id, Labels = [] };
        labelling.Add(entry);
        await labelling.SaveChangesAsync(Ct);

        await using var transaction = await labelling.Database.BeginTransactionAsync(Ct);
        entry.Labels.Add(await labelling.FinancialLabels.SingleAsync(x => x.Id == labelId, Ct));
        await labelling.SaveChangesAsync(Ct);
        await using var removing = database.NewContext();
        var removal = Task.Run(() => Service(removing).Delete(labelId, Ct), Ct);
        Assert.NotSame(removal, await Task.WhenAny(removal, Task.Delay(TimeSpan.FromSeconds(2), Ct)));
        await transaction.CommitAsync(Ct);

        Assert.Equal(LabelChangeOutcome.Saved, (await removal).Outcome);
    }

    // The second change starts when the first holds the lock and has not written yet.
    private static async Task<(LabelChangeResult First, LabelChangeResult Second)> Overlap(
        Database database, Func<LabelChangeService, Task<LabelChangeResult>> first, Func<LabelChangeService, Task<LabelChangeResult>> second)
    {
        await using var firstContext = database.NewContext();
        await using var secondContext = database.NewContext();
        Task<LabelChangeResult>? overlapping = null;
        var repository = new FinancialLabelsRepository(firstContext);
        var paused = new Mock<IFinancialLabelsRepository>();
        paused.Setup(x => x.LockForChange(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken token) =>
            {
                await repository.LockForChange(token);
                overlapping = Task.Run(() => second(Service(secondContext)), token);
                // It waits for the lock, so it cannot be over.
                Assert.NotSame(overlapping, await Task.WhenAny(overlapping, Task.Delay(TimeSpan.FromSeconds(2), token)));
            });
        paused.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns((CancellationToken token) => repository.GetLabels(token));
        paused.Setup(x => x.UpdateName(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((int id, string name, CancellationToken token) => repository.UpdateName(id, name, token));
        paused.Setup(x => x.Delete(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((int id, CancellationToken token) => repository.Delete(id, token));
        paused.Setup(x => x.AddClassification(It.IsAny<int>(), _kind, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((int id, string kind, string value, CancellationToken token) => repository.AddClassification(id, kind, value, token));

        var result = await first(Service(firstContext, paused.Object));
        return (result, await overlapping!);
    }

    private static LabelChangeService Service(AppDbContext context, IFinancialLabelsRepository? labels = null) =>
        new(labels ?? new FinancialLabelsRepository(context), new TransactionRuleRepository(context), new EfAtomicOperation(context));
}
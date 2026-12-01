using Bunit;
using FinanceManager.Components.Features.Transactions.Cash.Components.Import;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Cash.Components.Import;

[Trait("Category", "Unit")]
public class CurrencyEntryConflictResolverTests
{
    private static readonly DateTime _day = new(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SurplusConflict_RendersExistingMatchCountAndDetails_InsteadOfEmptyMessage()
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict(
            "c1",
            new ImportConflict(
                new CurrencyEntryImport(_day, -42.50m, "Corner Cafe", "Morning coffee"),
                ExistingEntry: null,
                Reason: "Import not found in existing",
                ExistingMatchCount: 2,
                MatchedExistingEntry: new CashEntry(1, _day, -42.50m)));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Contains("2 identical entries already recorded", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
        Assert.Contains("4 Mar 2025", cut.Markup);
        Assert.Contains("-42.50", cut.Markup);
    }

    [Fact]
    public async Task SurplusConflict_SingleMatch_UsesSingularText()
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict(
            "c1",
            new ImportConflict(
                new CurrencyEntryImport(_day, 10m),
                ExistingEntry: null,
                Reason: "Import not found in existing",
                ExistingMatchCount: 1,
                MatchedExistingEntry: new CashEntry(1, _day, 10m)));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Contains("1 identical entry already recorded", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
    }

    [Fact]
    public async Task MultipleSurplusConflictsForSameKey_DeduplicatesExistingMatchSummary()
    {
        await using var context = CreateContext();
        var matched = new CashEntry(1, _day, 10m);
        ImportJobConflict[] conflicts =
        [
            new("c1", new ImportConflict(new CurrencyEntryImport(_day, 10m, Description: "third"), null, "Import not found in existing", ExistingMatchCount: 2, MatchedExistingEntry: matched)),
            new("c2", new ImportConflict(new CurrencyEntryImport(_day, 10m, Description: "fourth"), null, "Import not found in existing", ExistingMatchCount: 2, MatchedExistingEntry: matched)),
        ];

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, conflicts));

        Assert.Contains("2 identical entries already recorded", cut.Markup);
        Assert.DoesNotContain("4 identical entries already recorded", cut.Markup);
    }

    [Fact]
    public async Task UnmatchedImportOnlyConflict_StillRendersNoExistingEntriesMessage()
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict(
            "c1",
            new ImportConflict(
                new CurrencyEntryImport(_day, 5m),
                ExistingEntry: null,
                Reason: "Import not found in existing"));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Contains("No existing entries for this day.", cut.Markup);
        Assert.DoesNotContain("already recorded", cut.Markup);
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var http = RecordingHttpHandler.ForEntryForms().CreateClient();
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        return context;
    }
}
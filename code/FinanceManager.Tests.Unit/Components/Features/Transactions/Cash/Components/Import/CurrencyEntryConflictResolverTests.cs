using Bunit;
using FinanceManager.Components.Features.Transactions.Cash.Components.Import;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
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
    public async Task SurplusConflict_RendersExistingMatchCountAndRowMultiplier_InsteadOfEmptyMessage()
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict(
            "c1",
            new ImportConflict(
                new CurrencyEntryImport(_day, -42.50m, "Corner Cafe", "Morning coffee"),
                ExistingEntry: null,
                Reason: "Import not found in existing",
                ExistingMatchCount: 2));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Contains("<b>2 identical entries</b> already recorded", cut.Markup);
        Assert.Contains("<b>×2</b>", cut.Markup);
        Assert.DoesNotContain("Not in your transactions yet.", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
        Assert.Contains("4 Mar 2025", cut.Markup);
        Assert.Contains("-42.50", cut.Markup);
    }

    [Fact]
    public async Task SurplusConflict_SingleMatch_UsesSingularTextAndRowMultiplier()
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict(
            "c1",
            new ImportConflict(
                new CurrencyEntryImport(_day, 10m),
                ExistingEntry: null,
                Reason: "Import not found in existing",
                ExistingMatchCount: 1));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Contains("<b>1 identical entry</b> already recorded", cut.Markup);
        Assert.Contains("<b>×1</b>", cut.Markup);
        Assert.DoesNotContain("Not in your transactions yet.", cut.Markup);
    }

    [Fact]
    public async Task MultipleSurplusConflictsForSameKey_DeduplicatesExistingMatchSummary()
    {
        await using var context = CreateContext();
        ImportJobConflict[] conflicts =
        [
            new("c1", new ImportConflict(new CurrencyEntryImport(_day, 10m, Description: "third"), null, "Import not found in existing", ExistingMatchCount: 2)),
            new("c2", new ImportConflict(new CurrencyEntryImport(_day, 10m, Description: "fourth"), null, "Import not found in existing", ExistingMatchCount: 2)),
        ];

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, conflicts));

        Assert.Contains("<b>2 identical entries</b> already recorded", cut.Markup);
        Assert.DoesNotContain("4 identical entries", cut.Markup);
        Assert.Single(cut.FindAll("b"), e => e.TextContent == "×2");
    }

    [Fact]
    public async Task MultipleDistinctSurplusKeys_UsesMatchingWordAndShowsPerRowMultipliers()
    {
        await using var context = CreateContext();
        ImportJobConflict[] conflicts =
        [
            new("c1", new ImportConflict(new CurrencyEntryImport(_day, -42.50m), null, "Import not found in existing", ExistingMatchCount: 2)),
            new("c2", new ImportConflict(new CurrencyEntryImport(_day.AddHours(2), -15m), null, "Import not found in existing", ExistingMatchCount: 1)),
        ];

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, conflicts));

        Assert.Contains("<b>3 matching entries</b> already recorded", cut.Markup);
        Assert.DoesNotContain("identical", cut.Markup);
        Assert.Contains("<b>×2</b>", cut.Markup);
        Assert.Contains("<b>×1</b>", cut.Markup);
    }

    [Fact]
    public async Task UnmatchedImportOnlyConflict_RendersNotInYourTransactionsYet()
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

        Assert.Contains("Not in your transactions yet.", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
        Assert.DoesNotContain("already recorded", cut.Markup);
    }

    [Fact]
    public async Task ImportedAndExistingCards_StackFullWidth_AndTheirTitleRowsWrap()
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict(
            "c1",
            new ImportConflict(new CurrencyEntryImport(_day, 10m), null, "Import not found in existing", ExistingMatchCount: 1));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        // The resolver sits in a narrow form column, so a viewport breakpoint grid would squeeze the cards side by side.
        var cards = cut.FindAll(".mud-paper.cursor-pointer");
        Assert.Equal(2, cards.Count);
        Assert.All(cards, card =>
        {
            Assert.Null(card.Closest(".mud-grid"));
            Assert.Contains("flex-wrap", card.QuerySelector(".mud-chip-container")!.ParentElement!.ClassList);
        });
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
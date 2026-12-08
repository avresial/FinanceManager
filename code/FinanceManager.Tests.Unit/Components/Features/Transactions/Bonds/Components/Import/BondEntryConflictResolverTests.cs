using Bunit;
using FinanceManager.Components.Features.Transactions.Bonds.Components.Import;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Tests.Unit.Components.Features.Transactions;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Bonds.Components.Import;

[Trait("Category", "Unit")]
public class BondEntryConflictResolverTests
{
    private static readonly DateTime _dayA = new(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _dayB = new(2026, 11, 4, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SendsEveryFileRowOfEachAcceptedDayAndBond_AndNothingOfTheKeptOnes()
    {
        var handler = RecordingHttpHandler.ForEntryForms(saved: new BondImportResult(1, 0, [], []));
        await using var context = CreateContext(handler);
        // Bond 1 on day A is imported, so every bond 1 row of that day goes, including a key that was never offered.
        // Bond 2 on the same day and bond 1 on day B are kept, so none of their rows go.
        BondEntryImportRecordDto[] rows =
        [
            new(_dayA, 5m, 1, "first"), new(_dayA, 5m, 1, "second"), new(_dayA.AddHours(9), 9m, 1, "paired"),
            new(_dayA, 7m, 2, "other bond"), new(_dayB, 5m, 1, "skipped day"),
        ];
        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, rows)
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1), Conflict(_dayA, 7m, 2), Conflict(_dayB, 5m, 1)]));

        Assert.Contains("3 conflicts", cut.Markup);
        await cut.InvokeAsync(() => cut.Instance.Pick(_dayA, 1, BondEntryConflictResolver.ResolveChoice.Imported));
        await cut.InvokeAsync(() => cut.Instance.Pick(_dayA, 2, BondEntryConflictResolver.ResolveChoice.Existing));
        await cut.InvokeAsync(() => cut.Instance.Pick(_dayB, 1, BondEntryConflictResolver.ResolveChoice.Existing));
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        var request = Assert.Single(handler.Requests, r => r.PathAndQuery == "/api/transactions/bonds/import/resolve");
        var sent = JsonSerializer.Deserialize<BondEntryImportRecordDto[]>(request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(["first", "second", "paired"], sent.Select(row => row.Description));
    }

    [Fact]
    public async Task WhenEveryDayIsSkipped_SendsNothing()
    {
        var handler = RecordingHttpHandler.ForEntryForms(saved: new BondImportResult(0, 0, [], []));
        await using var context = CreateContext(handler);
        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "first")])
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1)]));

        await cut.InvokeAsync(() => cut.Instance.Pick(_dayA, 1, BondEntryConflictResolver.ResolveChoice.Existing));
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        Assert.DoesNotContain(handler.Requests, r => r.PathAndQuery.Contains("/import/resolve", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhenTheServerReportsFailedRows_ShowsThemAndDoesNotCompleteTheImport()
    {
        var handler = RecordingHttpHandler.ForEntryForms(saved: new BondImportResult(0, 1, ["Posting date must be UTC."], []));
        await using var context = CreateContext(handler);
        var submitted = 0;
        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "first")])
            .Add(x => x.OnSubmitted, () => submitted++)
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1)]));
        await cut.InvokeAsync(() => cut.Instance.Pick(_dayA, 1, BondEntryConflictResolver.ResolveChoice.Imported));

        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        Assert.Equal(0, submitted);
        Assert.Contains("1 entries could not be imported: Posting date must be UTC.", cut.Find(".mud-alert").TextContent);
    }

    [Fact]
    public async Task WhenTheServerRejectsTheRequest_ShowsItsValidationMessage()
    {
        const string message = "Bond units can have at most 2 decimal places. The row dated 2026-11-03 has 0.334.";
        var handler = new RecordingHttpHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/import/resolve", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(message) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<BondDetails>()) });
        await using var context = CreateContext(handler);
        var submitted = 0;
        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 0.334m, 1, "first")])
            .Add(x => x.OnSubmitted, () => submitted++)
            .Add(x => x.Conflicts, [Conflict(_dayA, 0.334m, 1)]));
        await cut.InvokeAsync(() => cut.Instance.Pick(_dayA, 1, BondEntryConflictResolver.ResolveChoice.Imported));

        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        Assert.Equal(0, submitted);
        Assert.Contains(message, cut.Find(".mud-alert").TextContent);
    }

    [Fact]
    public async Task SurplusConflict_RendersExistingMatchCountAndDetails_InsteadOfEmptyMessage()
    {
        var handler = RecordingHttpHandler.ForEntryForms(bonds: [new BondDetails { Id = 1, Name = "EDO0130", Type = BondType.InflationBond, Currency = DefaultCurrency.PLN }]);
        await using var context = CreateContext(handler);
        var surplus = new BondImportConflict(
            new BondEntryImport(_dayA, 10m, 1, "third"),
            ExistingEntry: null,
            Reason: "Import not found in existing",
            ExistingMatchCount: 2);

        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 10m, 1, "third")])
            .Add(x => x.Conflicts, [surplus]));

        Assert.Contains("<b>2 identical entries</b> already recorded", cut.Markup);
        Assert.Contains("<b>×2</b>", cut.Markup);
        Assert.DoesNotContain("Not in your transactions yet.", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
        Assert.Contains("EDO0130", cut.Markup);
    }

    [Fact]
    public async Task MultipleSurplusConflictsForSameKey_DeduplicatesExistingMatchSummary()
    {
        var handler = RecordingHttpHandler.ForEntryForms(bonds: [new BondDetails { Id = 1, Name = "EDO0130", Type = BondType.InflationBond, Currency = DefaultCurrency.PLN }]);
        await using var context = CreateContext(handler);
        BondImportConflict[] conflicts =
        [
            new(new BondEntryImport(_dayA, 10m, 1, "third"), null, "Import not found in existing", ExistingMatchCount: 2),
            new(new BondEntryImport(_dayA, 10m, 1, "fourth"), null, "Import not found in existing", ExistingMatchCount: 2),
        ];

        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 10m, 1, "third"), new BondEntryImportRecordDto(_dayA, 10m, 1, "fourth")])
            .Add(x => x.Conflicts, conflicts));

        Assert.Contains("<b>2 identical entries</b> already recorded", cut.Markup);
        Assert.DoesNotContain("4 identical entries", cut.Markup);
        Assert.Single(cut.FindAll("b"), e => e.TextContent == "×2");
    }

    [Fact]
    public async Task SurplusRowsOfTwoBondsOnOneDay_AreSeparateConflicts_EachWithItsOwnMatchSummary()
    {
        var handler = RecordingHttpHandler.ForEntryForms(bonds:
        [
            new BondDetails { Id = 1, Name = "EDO0130", Type = BondType.InflationBond, Currency = DefaultCurrency.PLN },
            new BondDetails { Id = 2, Name = "COI0129", Type = BondType.InflationBond, Currency = DefaultCurrency.PLN },
        ]);
        await using var context = CreateContext(handler);
        BondImportConflict[] conflicts =
        [
            new(new BondEntryImport(_dayA, 10m, 1, "bond A"), null, "Import not found in existing", ExistingMatchCount: 2),
            new(new BondEntryImport(_dayA, 5m, 2, "bond B"), null, "Import not found in existing", ExistingMatchCount: 1),
        ];

        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 10m, 1, "bond A"), new BondEntryImportRecordDto(_dayA, 5m, 2, "bond B")])
            .Add(x => x.Conflicts, conflicts));

        Assert.Contains("2 conflicts", cut.Markup);
        Assert.Contains("<b>2 identical entries</b> already recorded", cut.Markup);
        Assert.Contains("<b>1 identical entry</b> already recorded", cut.Markup);
        Assert.DoesNotContain("3 matching entries", cut.Markup);
        Assert.Contains("<b>×2</b>", cut.Markup);
        Assert.Contains("<b>×1</b>", cut.Markup);
        Assert.Contains("EDO0130", cut.Markup);
        Assert.Contains("COI0129", cut.Markup);
    }

    [Fact]
    public async Task UnmatchedImportOnlyConflict_RendersNotInYourTransactionsYet()
    {
        var handler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler);
        var unmatched = new BondImportConflict(
            new BondEntryImport(_dayA, 5m, 1, "new"),
            ExistingEntry: null,
            Reason: "Import not found in existing");

        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "new")])
            .Add(x => x.Conflicts, [unmatched]));

        Assert.Contains("Not in your transactions yet.", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
        Assert.DoesNotContain("already recorded", cut.Markup);
    }

    [Fact]
    public async Task ExistingRowMissingFromTheFile_IsMarkedNotInFile_AndWillBeRemovedOnceImportedIsPicked()
    {
        var handler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler);
        var missingFromFile = new BondImportConflict(null, new BondEntry(4, _dayA.AddHours(12), 2m, 1), "Existing not found in import");

        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "incoming")])
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1), missingFromFile]));

        Assert.Equal("Not in file", cut.Find("[data-testid=existing-not-in-file]").TextContent.Trim());
        Assert.Contains("imported makes that day's entries of the bond match the file", cut.Markup);

        await cut.InvokeAsync(() => cut.Instance.Pick(_dayA, 1, BondEntryConflictResolver.ResolveChoice.Imported));

        var label = cut.Find("[data-testid=existing-not-in-file]");
        Assert.Equal("Will be removed", label.TextContent.Trim());
        Assert.Contains("mud-error-text", label.ClassList);
        Assert.Contains("will match the file", cut.Markup);
        // The row being removed and its card stay at full contrast; only the rows that stay are dimmed.
        var existingCard = cut.FindAll(".mud-paper.cursor-pointer")[1];
        Assert.DoesNotContain("opacity", existingCard.GetAttribute("style") ?? string.Empty);
        Assert.DoesNotContain("opacity", label.Closest("tr")!.GetAttribute("style") ?? string.Empty);
        Assert.Contains(existingCard.QuerySelectorAll("tbody tr"), row => (row.GetAttribute("style") ?? string.Empty).Contains("opacity", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ImportedAndExistingCards_StackFullWidth_AndTheirTitleRowsWrap()
    {
        var handler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler);

        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "incoming")])
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1)]));

        // The resolver sits in a narrow form column, so a viewport breakpoint grid would squeeze the cards side by side.
        var cards = cut.FindAll(".mud-paper.cursor-pointer");
        Assert.Equal(2, cards.Count);
        Assert.All(cards, card =>
        {
            Assert.Null(card.Closest(".mud-grid"));
            Assert.Contains("flex-wrap", card.QuerySelector(".mud-chip-container")!.ParentElement!.ClassList);
        });
    }

    [Fact]
    public async Task ResolveWithErrorsAndNoFailedEntries_ShowsThatTheChangesCouldNotBeSaved()
    {
        var handler = RecordingHttpHandler.ForEntryForms(saved: new BondImportResult(0, 0, ["Delete failed."], []));
        await using var context = CreateContext(handler);
        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "incoming")])
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1)])
            .Add(x => x.OnSubmitted, () => throw new InvalidOperationException("The failed save must not report success.")));

        await cut.InvokeAsync(() => cut.Instance.Pick(_dayA, 1, BondEntryConflictResolver.ResolveChoice.Imported));
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        Assert.Contains("The changes could not be saved: Delete failed.", cut.Markup);
        Assert.DoesNotContain("0 entries could not be imported", cut.Markup);
    }

    // An incoming row whose key (day, units, definition) differs from the existing entry of the day, so it is a real conflict.
    private static BondImportConflict Conflict(DateTime day, decimal units, int bondDetailsId) => new(
        new BondEntryImport(day, units, bondDetailsId, "incoming"),
        new BondEntry(1, day, units + 100m, bondDetailsId), "Day already has entries.");

    private static BunitContext CreateContext(RecordingHttpHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var http = handler.CreateClient();
        context.Services.AddSingleton(new BondDetailsHttpClient(http));
        context.Services.AddSingleton(new BondTransactionsHttpClient(http));
        return context;
    }
}
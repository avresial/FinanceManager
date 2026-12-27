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
    public async Task SendsEveryFileRowForChosenBondDays()
    {
        var handler = RecordingHttpHandler.ForEntryForms(saved: new BondImportResult(1, 0, [], []));
        await using var context = CreateContext(handler);
        BondEntryImportRecordDto[] rows =
        [
            new(_dayA, 5m, 1, "first"), new(_dayA, 5m, 1, "second"), new(_dayA.AddHours(9), 9m, 1, "paired"),
            new(_dayA, 7m, 2, "other bond"), new(_dayB, 5m, 1, "other day"), new(_dayB, 5m, 3, "no conflict"),
        ];
        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, rows)
            .Add(x => x.ReviewedDays, [new(DateOnly.FromDateTime(_dayA), 1, "A1"), new(DateOnly.FromDateTime(_dayA), 2, "A2"), new(DateOnly.FromDateTime(_dayB), 1, "B1")])
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1), Conflict(_dayA, 7m, 2), Conflict(_dayB, 5m, 1)]));

        Assert.Contains("2 days already have entries", cut.Markup);
        await ChooseAsync(cut, "Match file for all");
        await cut.InvokeAsync(() => cut.FindAll(".review-day")[1].QuerySelectorAll("button")
            .Single(button => button.TextContent.Trim() == "Keep mine").ClickAsync(new()));
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        var request = Assert.Single(handler.Requests, r => r.PathAndQuery == "/api/transactions/bonds/import/resolve");
        var sent = JsonSerializer.Deserialize<BondImportResolveRequestDto>(request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(["first", "second", "paired", "other day"], sent.Rows.Select(row => row.Description));
        Assert.Equal(["A1", "B1"], sent.ReviewedDays.Select(day => day.SavedFingerprint)); // not the kept bond
    }

    [Fact]
    public async Task WhenEveryDayIsSkipped_SendsNothing()
    {
        var handler = RecordingHttpHandler.ForEntryForms(saved: new BondImportResult(0, 0, [], []));
        await using var context = CreateContext(handler);
        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "first")])
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1)]));

        await ChooseAsync(cut, "Keep mine for all");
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
        await ChooseAsync(cut, "Match file for all");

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
        await ChooseAsync(cut, "Match file for all");

        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        Assert.Equal(0, submitted);
        Assert.Contains(message, cut.Find(".mud-alert").TextContent);
    }

    [Fact]
    public async Task SurplusConflict_RendersBondName()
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
            .Add(x => x.Conflicts, [surplus, surplus with { ExistingEntry = new BondEntry(4, _dayA, 10m, 1) }]));

        Assert.Contains("EDO0130", cut.Markup);
        Assert.Equal("Extra row · same time and amount as 2 saved entries", cut.Find(".review-effect").TextContent);
        Assert.Equal("1 entry is in both and stays", cut.Find(".review-unchanged").TextContent);
    }

    [Fact]
    public async Task SurplusRowsOfTwoBondsOnOneDay_ShareADayHeading()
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

        Assert.Contains("1 day already has entries", cut.Markup);
        Assert.Equal("2 bond days left to choose", cut.Instance.Summary);
        Assert.Contains("EDO0130", cut.Markup);
        Assert.Contains("COI0129", cut.Markup);
    }

    [Fact]
    public async Task UnmatchedImportOnlyConflict_RendersOnlyInTheFile()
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

        Assert.Equal("Only in the file", cut.Find(".review-effect").TextContent);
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

        Assert.Equal("Only in your list", cut.Find("[data-testid=existing-not-in-file]").TextContent.Trim());

        await ChooseAsync(cut, "Match file for all");

        var label = cut.Find("[data-testid=existing-not-in-file]");
        Assert.Equal("Will be removed", label.TextContent.Trim());
        Assert.Contains("mud-error-text", label.ClassList);
        Assert.NotNull(label.Closest("li")!.QuerySelector("[data-crossed-out=true]"));
    }

    [Fact]
    public async Task ReviewShowsFileAndSavedColumns()
    {
        var handler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler);

        var cut = context.Render<BondEntryConflictResolver>(p => p
            .Add(x => x.ImportRows, [new BondEntryImportRecordDto(_dayA, 5m, 1, "incoming")])
            .Add(x => x.Conflicts, [Conflict(_dayA, 5m, 1)]));

        Assert.Equal(2, cut.FindAll(".review-day .review-columns ul").Count);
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

        await ChooseAsync(cut, "Match file for all");
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        Assert.Contains("The changes could not be saved: Delete failed.", cut.Markup);
        Assert.DoesNotContain("0 entries could not be imported", cut.Markup);
    }

    // An incoming row whose key (day, units, definition) differs from the existing entry of the day, so it is a real conflict.
    private static BondImportConflict Conflict(DateTime day, decimal units, int bondDetailsId) => new(
        new BondEntryImport(day, units, bondDetailsId, "incoming"),
        new BondEntry(1, day, units + 100m, bondDetailsId), "Day already has entries.");

    private static Task ChooseAsync(IRenderedComponent<BondEntryConflictResolver> cut, string label) =>
        cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == label).ClickAsync(new()));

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
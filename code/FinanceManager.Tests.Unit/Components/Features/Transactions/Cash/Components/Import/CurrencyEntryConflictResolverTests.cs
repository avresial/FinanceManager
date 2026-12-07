using Bunit;
using FinanceManager.Components.Features.Transactions.Cash.Components.Import;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using System.Net;
using System.Text.Json;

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
            .Add(x => x.CurrencyCode, "USD")
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Contains("<b>2 identical entries</b> already recorded", cut.Markup);
        Assert.Contains("<b>×2</b>", cut.Markup);
        Assert.DoesNotContain("Not in your transactions yet.", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
        Assert.Contains("4 Mar 2025", cut.Markup);
        Assert.Contains("-42.50", cut.Markup);
        Assert.Equal(["USD", "USD"], cut.FindAll("td .mud-typography-caption").Select(x => x.TextContent.Trim()));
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
    public async Task ExistingRowMissingFromTheFile_IsMarkedNotInFile_AndWillBeRemovedOnceImportedIsPicked()
    {
        await using var context = CreateContext();
        JobConflictsOfOneDay(out var conflicts);

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, conflicts));

        Assert.Equal("Not in file", cut.Find("[data-testid=existing-not-in-file]").TextContent.Trim());
        Assert.Contains("imported makes that day's transactions in this currency match the file", cut.Markup);

        await cut.InvokeAsync(() => cut.Instance.PickDay(_day.Date, CurrencyEntryConflictResolver.ResolveChoice.Imported));

        var label = cut.Find("[data-testid=existing-not-in-file]");
        Assert.Equal("Will be removed", label.TextContent.Trim());
        Assert.Contains("mud-error-text", label.ClassList);
        // The row being removed and its card stay at full contrast; only the rows that stay are dimmed.
        var existingCard = cut.FindAll(".mud-paper.cursor-pointer")[1];
        Assert.DoesNotContain("opacity", existingCard.GetAttribute("style") ?? string.Empty);
        Assert.DoesNotContain("opacity", label.Closest("tr")!.GetAttribute("style") ?? string.Empty);
        Assert.Contains(existingCard.QuerySelectorAll("tbody tr"), row => (row.GetAttribute("style") ?? string.Empty).Contains("opacity", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PickingADay_SendsTheSameSideForEveryConflictOfIt()
    {
        var handler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler);
        JobConflictsOfOneDay(out var conflicts);
        var jobId = Guid.NewGuid();
        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, jobId)
            .Add(x => x.JobConflicts, conflicts));

        await cut.InvokeAsync(() => cut.Instance.PickDay(_day.Date, CurrencyEntryConflictResolver.ResolveChoice.Imported));
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        var request = Assert.Single(handler.Requests, r => r.PathAndQuery == $"/api/transactions/cash/import/jobs/{jobId}/resolve");
        var sent = JsonSerializer.Deserialize<CurrencyImportResolveConflictsRequestDto>(request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(["surplus", "missing"], sent.Decisions.Select(d => d.ConflictId));
        Assert.All(sent.Decisions, d => Assert.True(d.PickImported && !d.PickExisting));
    }

    [Fact]
    public async Task FailedPost_InvokesOnResolveFailedInsteadOfReportingSuccess()
    {
        var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await using var context = CreateContext(handler);
        JobConflictsOfOneDay(out var conflicts);
        var jobId = Guid.NewGuid();
        var failures = 0;
        var successes = 0;
        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, jobId)
            .Add(x => x.JobConflicts, conflicts)
            .Add(x => x.OnResolveFailed, () => { failures++; })
            .Add(x => x.OnConflictsResolved, _ => { successes++; }));

        await cut.InvokeAsync(() => cut.Instance.PickDay(_day.Date, CurrencyEntryConflictResolver.ResolveChoice.Imported));
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"/api/transactions/cash/import/jobs/{jobId}/resolve", request.PathAndQuery);
        Assert.Equal(1, failures);
        Assert.Equal(0, successes);
    }

    // A conflicting day as the job publishes it: an incoming surplus row and an owner row the file does not carry.
    private static void JobConflictsOfOneDay(out IReadOnlyCollection<ImportJobConflict> conflicts) => conflicts =
    [
        new("surplus", new ImportConflict(new CurrencyEntryImport(_day, 5m), null, "Import not found in existing", ExistingMatchCount: 1)),
        new("missing", new ImportConflict(null, new CashEntry(9, _day.AddHours(2), 7m), "Existing not found in import")),
    ];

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

    private static BunitContext CreateContext(RecordingHttpHandler? handler = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var http = (handler ?? RecordingHttpHandler.ForEntryForms()).CreateClient();
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        return context;
    }
}
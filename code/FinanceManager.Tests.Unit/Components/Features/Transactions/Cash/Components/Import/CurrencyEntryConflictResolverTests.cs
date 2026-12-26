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
    public async Task SurplusConflict_RendersMatchCountAndCurrency()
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

        Assert.Contains("2 entries are in both and stay", cut.Markup);
        Assert.DoesNotContain("Not in your transactions yet.", cut.Markup);
        Assert.DoesNotContain("No existing entries for this day.", cut.Markup);
        Assert.Contains("4 Mar 2025", cut.Markup);
        Assert.Contains("-42.50", cut.Markup);
        Assert.Contains("USD", cut.Find(".review-amount").TextContent);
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
                ExistingMatchCount: 1));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Contains("1 entry is in both and stays", cut.Markup);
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

        Assert.Contains("2 entries are in both and stay", cut.Markup);
        Assert.DoesNotContain("4 identical entries", cut.Markup);
    }

    [Fact]
    public async Task MultipleDistinctSurplusKeys_CountsEachKey()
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

        Assert.Contains("3 entries are in both and stay", cut.Markup);
        Assert.DoesNotContain("identical", cut.Markup);
    }

    [Fact]
    public async Task UnmatchedImportOnlyConflict_RendersOnlyInTheFile()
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

        Assert.Contains("Only in the file", cut.Markup);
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

        Assert.Equal("Only in your list", cut.Find("[data-testid=existing-not-in-file]").TextContent.Trim());

        await ChooseAsync(cut, "Match file for all");

        var label = cut.Find("[data-testid=existing-not-in-file]");
        Assert.Equal("Will be removed", label.TextContent.Trim());
        Assert.Contains("mud-error-text", label.ClassList);
        Assert.NotNull(label.Closest("li")!.QuerySelector("[data-crossed-out=true]"));
    }

    [Fact]
    public async Task BulkChoiceCanBeOverriddenForADay()
    {
        var handler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler);
        JobConflictsOfOneDay(out var conflicts);
        conflicts = [.. conflicts, new("next-day", new ImportConflict(new CurrencyEntryImport(_day.AddDays(1), 8m), null, "File only"))];
        var jobId = Guid.NewGuid();
        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, jobId)
            .Add(x => x.JobConflicts, conflicts));

        await ChooseAsync(cut, "Match file for all");
        await cut.InvokeAsync(() => cut.FindAll(".review-day").Last().QuerySelectorAll("button")
            .Single(button => button.TextContent.Trim() == "Keep mine").ClickAsync(new()));
        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        var request = Assert.Single(handler.Requests, r => r.PathAndQuery == $"/api/transactions/cash/import/jobs/{jobId}/resolve");
        var sent = JsonSerializer.Deserialize<CurrencyImportResolveConflictsRequestDto>(request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(["surplus", "missing", "next-day"], sent.Decisions.Select(d => d.ConflictId));
        Assert.True(sent.Decisions[0].PickImported);
        Assert.True(sent.Decisions[1].PickImported);
        Assert.True(sent.Decisions[2].PickExisting);
    }

    [Fact]
    public async Task OneChoiceMarksEveryRemovalAndGuardsThePendingSubmission()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PendingResolveHandler(response.Task);
        await using var context = CreateContext(handler);
        var jobId = Guid.NewGuid();
        var conflicts = Enumerable.Range(0, 300).Select(index => new ImportJobConflict(
            $"saved-{index}", new ImportConflict(null, new CashEntry(index + 1, _day.AddDays(index), -7m), "Saved only"))).ToArray();
        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, jobId)
            .Add(x => x.JobConflicts, conflicts));

        Assert.Equal(300, cut.FindAll(".review-day").Count);
        await ChooseAsync(cut, "Match file for all");
        Assert.Equal(300, cut.FindAll("[data-crossed-out=true]").Count);
        await ChooseAsync(cut, "Keep mine for all");
        Assert.Empty(cut.FindAll("[data-crossed-out=true]"));

        var submit = cut.InvokeAsync(cut.Instance.SubmitAsync);
        try
        {
            cut.WaitForAssertion(() => Assert.False(cut.Instance.AllResolved));
            await cut.InvokeAsync(cut.Instance.SubmitAsync).WaitAsync(TimeSpan.FromSeconds(2), Xunit.TestContext.Current.CancellationToken);
        }
        finally
        {
            var status = new CurrencyImportJobStatusDto(jobId, AsyncImportJobState.Completed, 300, 300, 0, 0, 300, 300, [], [], true);
            response.TrySetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(status) });
            await submit;
        }
        Assert.Equal(1, handler.RequestCount);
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

        await ChooseAsync(cut, "Match file for all");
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
    public async Task ReviewShowsFileAndSavedColumns()
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict(
            "c1",
            new ImportConflict(new CurrencyEntryImport(_day, 10m), null, "Import not found in existing", ExistingMatchCount: 1));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [conflict]));

        Assert.Equal(2, cut.FindAll(".review-day .review-columns ul").Count);
    }

    private static Task ChooseAsync(IRenderedComponent<CurrencyEntryConflictResolver> cut, string label) =>
        cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == label).ClickAsync(new()));

    private static BunitContext CreateContext(HttpMessageHandler? handler = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var http = new HttpClient(handler ?? RecordingHttpHandler.ForEntryForms(), disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        return context;
    }

    private sealed class PendingResolveHandler(Task<HttpResponseMessage> response) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return response.WaitAsync(cancellationToken);
        }
    }
}
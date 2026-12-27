using Bunit;
using FinanceManager.Components.Features.Transactions.Cash.Components.Import;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Import.Components;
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

    [Theory]
    [InlineData(1, null)]
    [InlineData(2, "1 entry is in both and stays")]
    [InlineData(3, "2 entries are in both and stay")]
    public async Task RowsOfTheDayThatAreNoDifference_AreCountedAsInBoth(int fileRows, string? expected)
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict("c1", new ImportConflict(
            new CurrencyEntryImport(_day, -42.50m, "Corner Cafe", "Morning coffee"), ExistingEntry: null, Reason: "Import not found in existing"));

        var cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.CurrencyCode, "USD")
            .Add(x => x.FileRowsByDay, new Dictionary<DateOnly, int> { [DateOnly.FromDateTime(_day)] = fileRows })
            .Add(x => x.JobConflicts, [conflict]));

        if (expected is null)
            Assert.DoesNotContain("in both", cut.Markup);
        else
            Assert.Contains(expected, cut.Markup);
        Assert.Contains("4 Mar 2025", cut.Markup);
        Assert.Equal("-42.50 USD", cut.Find(".review-amount").TextContent.Replace('\u00a0', ' '));
    }

    [Fact]
    public async Task AChoice_RendersOnlyItsOwnDay()
    {
        await using var context = CreateContext();
        ImportJobConflict[] conflicts =
        [
            new("c1", new ImportConflict(new CurrencyEntryImport(_day, 1m), null, "File only")),
            new("c2", new ImportConflict(new CurrencyEntryImport(_day.AddDays(1), 2m), null, "File only")),
        ];
        var cut = context.Render<CurrencyEntryConflictResolver>(p => p.Add(x => x.JobConflicts, conflicts));
        var days = cut.FindComponents<ImportConflictDay>();
        var renders = days.Select(day => day.RenderCount).ToArray();

        await cut.InvokeAsync(() => cut.FindAll("button").First(button => button.TextContent == "Match file").ClickAsync(new()));

        Assert.Equal("1 day left to choose", cut.Instance.Summary);
        Assert.Equal(renders[0] + 1, days[0].RenderCount);
        Assert.Equal(renders[1], days[1].RenderCount);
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

        Assert.Equal("Only in the file", cut.Find(".review-effect").TextContent);
    }

    [Theory]
    [InlineData(1, "same time and amount as a saved entry")]
    [InlineData(2, "same time and amount as 2 saved entries")]
    public async Task ARowThatWouldDoubleASavedEntry_SaysSo(int saved, string expected)
    {
        await using var context = CreateContext();
        var conflict = new ImportJobConflict("c1", new ImportConflict(new CurrencyEntryImport(_day, 5m), null, "Surplus", ExistingMatchCount: saved));
        var cut = context.Render<CurrencyEntryConflictResolver>(p => p.Add(x => x.JobConflicts, [conflict]));

        Assert.Equal($"Extra row · {expected}", cut.Find(".review-effect").TextContent);

        await ChooseAsync(cut, "Match file");
        Assert.Equal($"Will be added · {expected}", cut.Find(".review-effect").TextContent);
        Assert.Equal("Listed changes: adds 1", cut.Instance.Summary);

        await ChooseAsync(cut, "Keep mine");
        Assert.Equal("Left out", cut.Find(".review-effect").TextContent);
        Assert.Equal("No listed changes", cut.Instance.Summary);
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
        Assert.Equal("Listed changes: adds 1, removes 1", cut.Instance.Summary);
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

    [Fact]
    public async Task ARefusedOutdatedReview_SaysWhy_ShowsTheFreshDay_AndKeepsTheOtherChoices()
    {
        var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        await using var context = CreateContext(handler);
        ImportJobConflict[] kept =
        [
            new("day-2", new ImportConflict(new CurrencyEntryImport(_day.AddDays(1), 2m), null, "File only")),
            new("day-3", new ImportConflict(new CurrencyEntryImport(_day.AddDays(2), 3m), null, "File only")),
        ];
        ImportJobConflict[] fresh =
        [
            new("day-1-fresh", new ImportConflict(new CurrencyEntryImport(_day, 1m), null, "File only")),
            new("day-1-added", new ImportConflict(null, new CashEntry(9, _day.AddHours(2), 7m) { Description = "Added later" }, "Saved only")),
            .. kept,
        ];
        IRenderedComponent<CurrencyEntryConflictResolver>? cut = null;
        cut = context.Render<CurrencyEntryConflictResolver>(p => p
            .Add(x => x.JobId, Guid.NewGuid())
            .Add(x => x.JobConflicts, [new ImportJobConflict("day-1", new ImportConflict(new CurrencyEntryImport(_day, 1m), null, "File only")), .. kept])
            // The wizard reloads the job and passes on what the server holds now.
            .Add(x => x.OnResolveFailed, () => cut!.Render(next => next.Add(x => x.JobConflicts, fresh).Add(x => x.ShowSubmitError, true))));
        await ChooseAsync(cut, "Match file for all");

        await cut.InvokeAsync(cut.Instance.SubmitAsync);

        var alert = Assert.Single(cut.FindAll(".mud-alert")).TextContent;
        Assert.Contains("Nothing was saved", alert);
        Assert.Contains("4 Mar 2025", alert);
        Assert.DoesNotContain("5 Mar 2025", alert);
        Assert.Contains("Added later", cut.Markup);
        Assert.Equal("1 day left to choose", cut.Instance.Summary);
        Assert.False(cut.Instance.AllResolved);
        Assert.Equal(["false", "true", "true"], cut.FindAll(".review-choice button").Where(button => button.TextContent == "Match file").Select(button => button.GetAttribute("aria-pressed")));

        await cut.InvokeAsync(() => cut.FindAll("button").First(button => button.TextContent == "Keep mine").ClickAsync(new()));
        Assert.True(cut.Instance.AllResolved);
        await cut.InvokeAsync(cut.Instance.SubmitAsync);
        Assert.Contains("day-1-added", handler.Requests.Last().Body);
        Assert.Empty(cut.FindAll(".mud-alert-text-warning"));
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
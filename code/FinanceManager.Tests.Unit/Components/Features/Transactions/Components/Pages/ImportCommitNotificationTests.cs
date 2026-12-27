using Bunit;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Components.Import;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Components.Import;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Services;
using FinanceManager.Components.Features.Transactions.Components.Pages;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Features.Transactions.Import.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Layout;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using FinanceManager.Domain.Transactions.Import.Dtos;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components.Pages;

/// <summary>
/// A cash or bond import commits entries that can turn the Welcome page into the dashboard, so the wizards announce
/// the commit through the same event the entry forms use.
/// </summary>
[Trait("Category", "Unit")]
public class ImportCommitNotificationTests
{
    private const string _bondCsv = "Date,Amount,Bond\n2026-01-01 10:00:00,100,Treasury\n";

    [Fact]
    public async Task BondImport_PublishesTheCommit()
    {
        await using var context = CreateContext(BondRoutes(imported: 1, conflicts: []));
        var published = Count(context);
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));

        await BeginBondImport(cut);

        cut.WaitForAssertion(() => Assert.Equal(1, published()));
    }

    [Fact]
    public async Task BondImport_ThatOnlyFindsDuplicates_PublishesNothing()
    {
        await using var context = CreateContext(BondRoutes(imported: 0, conflicts: []));
        var published = Count(context);
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));

        await BeginBondImport(cut);

        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<ImportCompletePanel>()));
        Assert.Equal(0, published());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task BondImport_WithRefusedRows_SaysSo_AndIsNotComplete(int imported)
    {
        await using var context = CreateContext(BondRoutes(imported, conflicts: [], failed: 2));
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));

        await BeginBondImport(cut);

        cut.WaitForAssertion(() => Assert.Contains($"{imported} imported, 2 not imported: Unknown bond definition.", cut.Markup));
        Assert.Empty(cut.FindComponents<ImportCompletePanel>());
    }

    [Fact]
    public async Task BondImport_AcceptedConflicts_PublishWhenTheyAreCommitted()
    {
        var existing = new BondEntry(1, new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc), 50, 1) { UserId = 5 };
        var incoming = new BondEntryImport(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc), 100, 1, string.Empty);
        await using var context = CreateContext(BondRoutes(imported: 0, conflicts: [new BondImportConflict(incoming, existing, "Same day")]));
        var published = Count(context);
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));
        await BeginBondImport(cut);
        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<BondEntryConflictResolver>()));
        Assert.Equal(0, published());

        var resolver = cut.FindComponent<BondEntryConflictResolver>();
        await cut.InvokeAsync(() => cut.FindAll("button").First(button => button.TextContent.Contains("Match file for all")).ClickAsync(new()));
        await cut.InvokeAsync(() => resolver.Instance.SubmitAsync());

        cut.WaitForAssertion(() => Assert.Equal(1, published()));
    }

    [Fact]
    public async Task BondReview_ReopensAfterNavigationUntilTheDecisionIsSaved()
    {
        var date = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        await using var context = CreateContext(BondRoutes(imported: 0, conflicts:
            [new BondImportConflict(new BondEntryImport(date, 100, 1), null, "File difference")]));
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));
        await BeginBondImport(cut);
        cut.WaitForAssertion(() => Assert.Equal("1 bond day left to choose", cut.Find("p[role=status]").TextContent));

        cut.Render(p => p.Add(x => x.Kind, "unknown"));
        cut.Render(p => p.Add(x => x.Kind, "bond"));
        cut.WaitForAssertion(() => Assert.Equal("1 bond day left to choose", cut.Find("p[role=status]").TextContent));
        await ClickButton(cut, "Keep mine for all");
        await ClickButton(cut, "Finish");
        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<ImportCompletePanel>()));

        cut.Render(p => p.Add(x => x.Kind, "unknown"));
        cut.Render(p => p.Add(x => x.Kind, "bond"));
        Assert.Empty(cut.FindComponents<BondEntryConflictResolver>());
        Assert.Contains("Drop CSV file here", cut.Markup);
    }

    [Fact]
    public async Task AnOutdatedBondReview_SaysWhy_ShowsTheFreshDay_KeepsTheOtherChoice_AndSavesOnceReviewedAgain()
    {
        var first = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var second = first.AddDays(1);
        var routes = BondRoutes(imported: 0, conflicts: []);
        List<string> sent = [];
        await using var context = CreateContext(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/bonds/import", StringComparison.Ordinal))
                return Json(new BondImportResult(0, 0, [], [FileOnly(first), FileOnly(second)]) { ReviewedDays = [Reviewed(first, "old"), Reviewed(second, "same")] });
            if (!path.EndsWith("/bonds/import/resolve", StringComparison.Ordinal))
                return routes(request);

            sent.Add(await request.Content!.ReadAsStringAsync());
            return sent.Count > 1
                ? Json(new BondImportResult(1, 0, [], []))
                : new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = JsonContent.Create(new BondImportResult(0, 0, [],
                        [FileOnly(first), new(null, new BondEntry(7, first.AddHours(1), 3m, 1) { Description = "Added later" }, "Existing not found in import")])
                    { ReviewedDays = [Reviewed(first, "fresh")] })
                };
        });
        var published = Count(context);
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));
        await BeginBondImport(cut);
        await ClickButton(cut, "Match file for all");

        await ClickButton(cut, "Finish");

        var alert = Assert.Single(cut.FindAll(".mud-alert")).TextContent;
        Assert.Contains("Nothing was saved", alert);
        Assert.Contains("1 Jan 2026 · Treasury", alert);
        Assert.Contains("Added later", cut.Markup);
        Assert.Equal("1 bond day left to choose", cut.Find("p[role=status]").TextContent);
        Assert.Equal(["false", "true"], cut.FindAll(".review-choice button").Where(button => button.TextContent == "Match file").Select(button => button.GetAttribute("aria-pressed")));
        Assert.Equal(0, published());

        await cut.InvokeAsync(() => cut.FindAll(".review-choice button").First(button => button.TextContent == "Match file").ClickAsync(new()));
        await ClickButton(cut, "Finish");

        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<ImportCompletePanel>()));
        Assert.Contains("\"old\"", sent[0]);
        Assert.Contains("\"fresh\"", sent[1]);
        Assert.Contains("\"same\"", sent[1]);
        Assert.DoesNotContain("\"old\"", sent[1]);
        Assert.Equal(1, published());

        static BondImportConflict FileOnly(DateTime date) => new(new BondEntryImport(date, 100, 1), null, "File difference");
        static BondImportReviewedDay Reviewed(DateTime date, string fingerprint) => new(DateOnly.FromDateTime(date), 1, fingerprint);
    }

    [Fact]
    public async Task ASavingBondReview_KeepsThePageOpen_ExceptForTheLogin()
    {
        var date = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var routes = BondRoutes(imported: 0, conflicts: [new BondImportConflict(new BondEntryImport(date, 100, 1), null, "File difference")]);
        var saving = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var context = CreateContext(request => request.RequestUri!.AbsolutePath.EndsWith("/resolve", StringComparison.Ordinal)
            ? saving.Task
            : Task.FromResult(routes(request)));
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));
        await BeginBondImport(cut);
        await ClickButton(cut, "Match file for all");
        var finish = ClickButton(cut, "Finish");
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        try
        {
            await cut.InvokeAsync(() => navigation.NavigateTo("/Transactions"));
            Assert.False(navigation.Uri.EndsWith("/Transactions", StringComparison.Ordinal));
            Assert.Contains("still being saved", context.Services.GetRequiredService<StatusMessages>().Current!.Text);

            await cut.InvokeAsync(() => navigation.NavigateTo("Login"));
            Assert.EndsWith("/Login", navigation.Uri);
        }
        finally
        {
            saving.SetResult(Json(new BondImportResult(1, 0, [], [])));
            await finish;
        }
    }

    [Fact]
    public async Task ACashReview_CountsTheRowsInBoth_ReopensAndCanBeCleared()
    {
        var jobId = Guid.NewGuid();
        var day = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var conflict = new ImportJobConflict("c1", new ImportConflict(new CurrencyEntryImport(day, 10m), null, "File difference"));
        var status = Status(jobId, AsyncImportJobState.CompletedWithConflicts, processed: 3, imported: 0, completed: true, conflict);
        var fallback = BondRoutes(imported: 0, conflicts: []);
        await using var context = CreateContext(request => request.RequestUri!.AbsolutePath == $"/api/transactions/cash/import/jobs/{jobId}"
            ? Json(status)
            : fallback(request));
        var session = context.Services.GetRequiredService<ImportReviewSession>();
        session.Cash = (jobId, "PLN", "november.csv", new Dictionary<DateOnly, int> { [DateOnly.FromDateTime(day)] = 3 });

        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));

        cut.WaitForAssertion(() => Assert.Equal("1 day left to choose", cut.Find("p[role=status]").TextContent));
        Assert.Equal("2 entries are in both and stay", cut.Find(".review-unchanged").TextContent);

        await ClickButton(cut, "Clear");
        cut.WaitForAssertion(() => Assert.Contains("Drop CSV file here", cut.Markup));
        Assert.Null(session.Cash);
    }

    [Fact]
    public void SigningOut_ForgetsTheStartedReviews()
    {
        var login = new Mock<ILoginService>();
        using var session = new ImportReviewSession(login.Object) { Investment = (Guid.NewGuid(), "june.csv") };
        session.Cash = (Guid.NewGuid(), "PLN", "november.csv", new Dictionary<DateOnly, int>());

        login.Raise(service => service.LogginStateChanged += null, true);
        Assert.NotNull(session.Cash);

        login.Raise(service => service.LogginStateChanged += null, false);
        Assert.Null(session.Cash);
        Assert.Null(session.Investment);
    }

    [Fact]
    public async Task CashImport_FromAnEmptySession_PublishesOncePerFinishedJobWithImportedEntries()
    {
        await using var context = CreateContext(BondRoutes(imported: 0, conflicts: []));
        var published = Count(context);
        var tracker = context.Services.GetRequiredService<CurrencyImportJobTracker>();
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));
        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<ImportCurrencyEntriesComponent>()));
        var jobId = Guid.NewGuid();
        tracker.JobId = jobId;

        await cut.InvokeAsync(() => tracker.Receive(Status(jobId, AsyncImportJobState.Running, processed: 1, imported: 1, completed: false)));
        Assert.Equal(0, published());

        await cut.InvokeAsync(() => tracker.Receive(Status(jobId, AsyncImportJobState.Completed, processed: 3, imported: 3, completed: true)));
        cut.WaitForAssertion(() => Assert.Equal(1, published()));
        await cut.InvokeAsync(() => tracker.Receive(Status(jobId, AsyncImportJobState.Completed, processed: 3, imported: 3, completed: true)));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(1, published());
    }

    [Fact]
    public async Task CashImport_ThatImportedNothing_PublishesNothing()
    {
        await using var context = CreateContext(BondRoutes(imported: 0, conflicts: []));
        var published = Count(context);
        var tracker = context.Services.GetRequiredService<CurrencyImportJobTracker>();
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));
        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<ImportCurrencyEntriesComponent>()));
        var jobId = Guid.NewGuid();
        tracker.JobId = jobId;

        await cut.InvokeAsync(() => tracker.Receive(Status(jobId, AsyncImportJobState.Failed, processed: 3, imported: 0, completed: true)));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(0, published());
    }

    [Fact]
    public async Task CashImport_ResolvedConflicts_Publish()
    {
        await using var context = CreateContext(BondRoutes(imported: 0, conflicts: []));
        var published = Count(context);
        var tracker = context.Services.GetRequiredService<CurrencyImportJobTracker>();
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));
        cut.WaitForAssertion(() => Assert.NotNull(cut.FindComponent<ImportCurrencyEntriesComponent>()));
        var jobId = Guid.NewGuid();
        tracker.JobId = jobId;
        var conflict = new ImportJobConflict("c1", new ImportConflict(null, null, "Same day"));
        await cut.InvokeAsync(() => tracker.Receive(Status(jobId, AsyncImportJobState.Running, processed: 1, imported: 0, completed: false, conflict)));

        // What the resolver reports to the wizard once the server has accepted the decisions.
        await cut.InvokeAsync(() => cut.FindComponent<ImportCurrencyEntriesComponent>().Instance.OnConflictsResolved(["c1"]));

        cut.WaitForAssertion(() => Assert.Equal(1, published()));
    }

    [Theory]
    [InlineData("SubmitConflictsAsync")]
    [InlineData("Clear")]
    [InlineData("BeginImport")]
    public async Task CashImport_FailedSubmit_ShowsTheErrorAfterRemountUntilTheNextAction(string action)
    {
        var jobId = Guid.NewGuid();
        var conflict = new ImportJobConflict("c1", new ImportConflict(
            new CurrencyEntryImport(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc), 10m), null, "Same day"));
        var reopened = Status(jobId, AsyncImportJobState.WaitingForResolution, processed: 3, imported: 0, completed: false, conflict);
        var postStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newImportRequested = false;
        var fallback = BondRoutes(imported: 0, conflicts: []);
        await using var context = CreateContext(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == $"/api/transactions/cash/import/jobs/{jobId}/resolve")
            {
                return postStarted.TrySetResult()
                    ? postResponse.Task
                    : Task.FromResult(Json(reopened));
            }

            if (path == "/api/transactions/cash/import")
            {
                newImportRequested = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            return Task.FromResult(path == $"/api/transactions/cash/import/jobs/{jobId}" ? Json(reopened) : fallback(request));
        });
        var tracker = context.Services.GetRequiredService<CurrencyImportJobTracker>();
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));
        if (action == "BeginImport")
            await MapImportColumns(cut);
        var wizard = cut.FindComponent<ImportCurrencyEntriesComponent>().Instance;

        // Put the wizard on its conflict step with an already-started job, without starting a SignalR connection.
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        await cut.InvokeAsync(() =>
        {
            typeof(ImportCurrencyEntriesComponent).GetField("_startedImport", fields)!.SetValue(wizard, (jobId, "PLN"));
            typeof(ImportEntriesComponentBase<ImportCurrencyEntriesComponent>).GetField("_stepIndex", fields)!.SetValue(wizard, 2);
            tracker.JobId = jobId;
            tracker.Receive(reopened with { Status = AsyncImportJobState.CompletedWithConflicts, IsCompleted = true });
        });
        var originalResolver = cut.FindComponent<CurrencyEntryConflictResolver>().Instance;
        await cut.InvokeAsync(() => originalResolver.PickAll(CurrencyEntryConflictResolver.ResolveChoice.Imported));
        var submit = cut.InvokeAsync(originalResolver.SubmitAsync);

        try
        {
            await postStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
            await cut.InvokeAsync(() => tracker.Receive(reopened with
            {
                Status = AsyncImportJobState.Completed,
                IsCompleted = true,
                ResolvedConflictCount = 1,
                Conflicts = [conflict with { IsResolved = true }]
            }));
            cut.WaitForAssertion(() => Assert.Empty(cut.FindComponents<CurrencyEntryConflictResolver>()));
        }
        finally
        {
            postResponse.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            await submit;
        }

        cut.WaitForAssertion(() =>
        {
            var remounted = cut.FindComponent<CurrencyEntryConflictResolver>();
            Assert.NotSame(originalResolver, remounted.Instance);
            Assert.Contains("Could not save the import decision.", remounted.Markup);
        });

        if (action == "SubmitConflictsAsync")
        {
            var resolver = cut.FindComponent<CurrencyEntryConflictResolver>().Instance;
            await cut.InvokeAsync(() => resolver.PickAll(CurrencyEntryConflictResolver.ResolveChoice.Imported));
        }

        var operation = typeof(ImportCurrencyEntriesComponent).GetMethod(action, fields | BindingFlags.Public)!;
        await cut.InvokeAsync(() => (Task)operation.Invoke(wizard, null)!);

        Assert.Null(typeof(ImportCurrencyEntriesComponent).GetField("_failedJobId", fields)!.GetValue(wizard));
        if (action == "SubmitConflictsAsync")
            Assert.True(Assert.Single(tracker.Conflicts).IsResolved);
        if (action == "BeginImport")
            Assert.True(newImportRequested);
    }

    [Fact]
    public async Task CashImport_WhileStartIsPending_OnlyStartsOneJob()
    {
        var releaseStart = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        var fallback = BondRoutes(imported: 0, conflicts: []);
        await using var context = CreateContext(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/transactions/cash/import")
                return Task.FromResult(fallback(request));

            return Interlocked.Increment(ref starts) == 1
                ? releaseStart.Task
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        });
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));
        await MapImportColumns(cut);
        var firstStart = ClickButton(cut, "Begin import");
        try
        {
            cut.WaitForAssertion(() => Assert.Equal(1, Volatile.Read(ref starts)));
            await cut.InvokeAsync(() => cut.FindAll("[role=tab]")[1].ClickAsync(new()));
            Assert.DoesNotContain(cut.FindAll("button"), button => button.TextContent.Trim() == "Begin import");
            Assert.Equal(1, Volatile.Read(ref starts));
        }
        finally
        {
            releaseStart.SetResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
            await firstStart;
        }
    }

    private static CurrencyImportJobStatusDto Status(Guid jobId, AsyncImportJobState state, int processed, int imported, bool completed, params ImportJobConflict[] conflicts) =>
        new(jobId, state, 3, processed, imported, 0, conflicts.Length, 0, [], conflicts, completed);

    private static Func<int> Count(BunitContext context)
    {
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => Interlocked.Increment(ref published);
        return () => Volatile.Read(ref published);
    }

    // Upload, map (suggested by the server), continue and begin the import.
    private static async Task BeginBondImport(IRenderedComponent<TransactionsImportPage> cut)
    {
        await MapImportColumns(cut);
        await ClickButton(cut, "Begin import");
    }

    private static async Task MapImportColumns(IRenderedComponent<TransactionsImportPage> cut)
    {
        var file = new Mock<IBrowserFile>();
        file.SetupGet(x => x.Name).Returns("bonds.csv");
        file.SetupGet(x => x.Size).Returns(_bondCsv.Length);
        file.Setup(x => x.OpenReadStream(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns(() => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(_bondCsv)));
        await cut.InvokeAsync(() => cut.FindComponent<ImportCsvFileStep>().Instance.OnFilesChanged.InvokeAsync(new InputFileChangeEventArgs([file.Object])));
        cut.WaitForAssertion(() => Assert.False(cut.FindAll("button").Single(button => button.TextContent.Contains("Continue to mapping")).HasAttribute("disabled")));
        await ClickButton(cut, "Continue to mapping");
        cut.WaitForAssertion(() => Assert.False(cut.FindAll("button").Single(button => button.TextContent.Contains("Begin import")).HasAttribute("disabled")));
    }

    private static Task ClickButton(IRenderedComponent<TransactionsImportPage> cut, string label) =>
        cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == label).ClickAsync(new()));

    private static Func<HttpRequestMessage, HttpResponseMessage> BondRoutes(int imported, IReadOnlyList<BondImportConflict> conflicts, int failed = 0) => request =>
    {
        var path = request.RequestUri!.AbsolutePath;
        return path switch
        {
            "/api/Currency/GetAll" => Json(new List<Currency> { DefaultCurrency.PLN }),
            "/api/BondDetails" => Json(new List<BondDetails> { new("Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 } }),
            "/api/CsvHeaderMapping/SuggestMappings" => Json(new List<HeaderMappingResultDto>
            {
                new("Date", "PostingDate"), new("Amount", "ValueChange"), new("Bond", "Bond"),
            }),
            "/api/transactions/bonds/import" => Json(new BondImportResult(imported, failed, [.. Enumerable.Repeat("Unknown bond definition.", failed)], conflicts)),
            "/api/transactions/bonds/import/resolve" => Json(new BondImportResult(1, 0, [], [])),
            _ => new HttpResponseMessage(HttpStatusCode.NoContent),
        };
    };

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static BunitContext CreateContext(Func<HttpRequestMessage, HttpResponseMessage> routes)
    {
        return CreateContext(request => Task.FromResult(routes(request)));
    }

    private static BunitContext CreateContext(Func<HttpRequestMessage, Task<HttpResponseMessage>> routes)
    {
        var context = new BunitContext();
        context.AddStatusMessages();
        context.Services.AddScoped<ImportReviewSession>();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 5, UserName = "user", Password = string.Empty, UserRole = UserRole.User });
        context.Services.AddSingleton(login.Object);
        var http = new HttpClient(new Routes(routes)) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(http);
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new BondDetailsHttpClient(http));
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        context.Services.AddSingleton(new BondTransactionsHttpClient(http));
        context.Services.AddTransient<CsvHeaderMappingHttpClient>();
        context.Services.AddScoped<CurrencyImportJobTracker>();
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        return context;
    }

    private sealed class Routes(Func<HttpRequestMessage, Task<HttpResponseMessage>> routes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            routes(request);
    }
}
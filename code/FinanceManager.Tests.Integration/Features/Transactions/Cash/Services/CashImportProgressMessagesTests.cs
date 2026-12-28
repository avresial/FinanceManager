using FinanceManager.Api.Features.Transactions.Cash.Hubs;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Transactions.Cash.Services;

[Trait("Category", "Integration")]
public class CashImportProgressMessagesTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private readonly ConcurrentQueue<(string Method, object Payload)> _sent = new();
    private int _conflictDays;
    private bool _fails;

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        var proxy = new Mock<IClientProxy>();
        proxy.Setup(x => x.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, object?[], CancellationToken>((method, args, _) => _sent.Enqueue((method, args[0]!)))
            .Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients>();
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns(proxy.Object);
        var hub = new Mock<IHubContext<CashImportHub>>();
        hub.SetupGet(x => x.Clients).Returns(clients.Object);
        services.AddSingleton(hub.Object);

        var importService = new Mock<ICashImportService>();
        importService.Setup(x => x.ImportOwnerEntries(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<IEnumerable<CurrencyEntryImport>>(),
                It.IsAny<CancellationToken>(), It.IsAny<Func<IReadOnlyList<ImportConflict>, Task>?>(), It.IsAny<Func<int, int, int, Task>?>()))
            .Returns<int, int, IEnumerable<CurrencyEntryImport>, CancellationToken, Func<IReadOnlyList<ImportConflict>, Task>?, Func<int, int, int, Task>?>(
                async (_, _, entries, _, onConflicts, onProgress) =>
                {
                    var processed = 0;
                    foreach (var entry in entries)
                    {
                        await onConflicts!([new ImportConflict(entry, null, "Not found in existing")]);
                        await onProgress!(++processed, 0, 0);
                    }

                    return _fails ? throw new InvalidOperationException("Save failed.") : new ImportResult(0, 0, [], []);
                });
        services.AddSingleton(importService.Object);
    }

    // The amount sent must not grow with the square of the days: the whole list goes out once, when the job ends.
    [Theory]
    [InlineData(1, false, 77)]
    [InlineData(200, false, 77)]
    [InlineData(200, true, 77)]
    [InlineData(200, false, -77)]
    public async Task ConflictsAreSentOnceEach_AndTheWholeListOnlyWhenTheJobEnds(int days, bool fails, int owner)
    {
        (_conflictDays, _fails) = (days, fails);
        Authorize("owner", owner, UserRole.User);
        var entries = Enumerable.Range(0, _conflictDays)
            .Select(i => new CurrencyEntryImportRecordDto(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i), -1m))
            .ToList();

        using var response = await Client.PostAsJsonAsync("api/transactions/cash/import?currencyId=0", entries, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var end = await WaitForTheEnd();

        var deltas = _sent.Where(x => x.Method == "ConflictDiscovered").Select(x => (ImportJobConflict)x.Payload).ToList();
        var statuses = _sent.Where(x => x.Method == "ImportStatusUpdated").Select(x => (CurrencyImportJobStatusDto)x.Payload).ToList();
        Assert.Equal(days, deltas.Count);
        Assert.Same(end, Assert.Single(statuses, x => x.Conflicts.Count != 0));
        Assert.Equal(deltas, end.Conflicts);
        Assert.Equal(fails ? AsyncImportJobState.Failed : AsyncImportJobState.CompletedWithConflicts, end.Status);
        Assert.Equal(days, end.ConflictCount);
        var progress = statuses.Where(x => !x.IsCompleted && x.ProcessedEntries != 0).ToList();
        Assert.NotEmpty(progress);
        Assert.All(progress, x => Assert.Equal(x.ProcessedEntries, x.ConflictCount));
    }

    private async Task<CurrencyImportJobStatusDto> WaitForTheEnd()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var end = _sent.Select(x => x.Payload).OfType<CurrencyImportJobStatusDto>().FirstOrDefault(x => x.IsCompleted);
            if (end is not null) return end;
            await Task.Delay(20, timeout.Token);
        }
    }
}
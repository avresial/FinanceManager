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
using FinanceManager.Components.Features.Transactions.Investments.Components.Import;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components.Pages;

[Trait("Category", "Unit")]
public class TransactionsImportPageTests
{
    [Theory]
    [InlineData("cash")]
    [InlineData("Cash")]
    public async Task Cash_RendersTheCashWizard(string kind)
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, kind));

        Assert.NotNull(cut.FindComponent<ImportCurrencyEntriesComponent>());
        Assert.Empty(cut.FindComponents<ImportBondEntriesComponent>());
    }

    [Fact]
    public async Task Bond_RendersTheBondWizard()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "bond"));

        Assert.NotNull(cut.FindComponent<ImportBondEntriesComponent>());
        Assert.Empty(cut.FindComponents<ImportCurrencyEntriesComponent>());
    }

    [Fact]
    public async Task Investment_RendersTheTradeWizard()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "investment"));

        Assert.NotNull(cut.FindComponent<ImportInvestmentTradesComponent>());
        Assert.Contains("Upload a CSV of buys and sells", cut.Markup);
    }

    [Theory]
    [InlineData(null, 4)]
    [InlineData("Add file trades for all", 3, 4, 5)]
    [InlineData("Keep mine for all")]
    public async Task InvestmentReviewRetainsRowDefaultsAndBulkChoices(string? action, params int[] expectedRows)
    {
        var id = Guid.NewGuid();
        var buy = new InvestmentTradeImportRow(3, new DateOnly(2026, 3, 16), "CSPX", InvestmentTransactionTypeDto.Buy, 1m, 500m, "USD");
        var sell = buy with { RowNumber = 4, Type = InvestmentTransactionTypeDto.Sell };
        var unpriced = buy with { RowNumber = 5, UnitPrice = 0m };
        var review = new InvestmentImportJobStatus(id, true, 0, 0, 1, 0, [], [new(buy, 1), new(sell, 0), new(unpriced, 1)]);
        const string import = "/api/transactions/investment/import";
        var resolve = $"{import}/jobs/{id}/resolve";
        using var handler = new RecordingHttpHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsolutePath switch
            {
                import => JsonContent.Create(review),
                var path when path == resolve => JsonContent.Create(review with { Imported = expectedRows.Length, Conflicts = [] }),
                _ => JsonContent.Create(Array.Empty<int>())
            }
        });
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "investment"));
        var file = new Mock<IBrowserFile>();
        const string csv = "Date,Instrument,Side,Quantity,Unit price,Currency\n2026-03-16,CSPX,Sell,1,500,USD\n";
        file.SetupGet(x => x.Name).Returns("statement.csv");
        file.SetupGet(x => x.Size).Returns(csv.Length);
        file.Setup(x => x.OpenReadStream(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns(() => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)));
        await cut.InvokeAsync(() => cut.FindComponent<ImportCsvFileStep>().Instance.OnFilesChanged.InvokeAsync(new InputFileChangeEventArgs([file.Object])));

        Task ClickButton(string text) => cut.InvokeAsync(() =>
            cut.FindAll("button").Single(button => button.TextContent.Trim() == text).ClickAsync(new()));
        await ClickButton("Continue to mapping");
        await ClickButton("Begin import");
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("1 identical trade already recorded", cut.Markup);
            Assert.Contains("No identical trades", cut.Markup);
            Assert.Contains("Possible match without the unit price", cut.Markup);
            Assert.False(cut.FindAll("button").Single(button => button.TextContent.Trim() == "Finish").HasAttribute("disabled"));
        });

        if (action is not null) await ClickButton(action);
        await ClickButton("Finish");

        var submission = Assert.Single(handler.Requests, request => request.PathAndQuery == resolve);
        Assert.Equal(expectedRows, JsonSerializer.Deserialize<int[]>(submission.Body)!.Order());
        Assert.Equal(expectedRows.Length switch { 0 => "No trades added.", 1 => "Added 1 trade.", var count => $"Added {count} trades." },
            context.Services.GetRequiredService<StatusMessages>().Current!.Text);
    }

    [Fact]
    public async Task ARunningInvestmentImport_LetsTheUserLeave_AndReopensItsReview()
    {
        var id = Guid.NewGuid();
        var isComplete = false;
        var trade = new InvestmentTradeImportRow(3, new DateOnly(2026, 3, 16), "CSPX", InvestmentTransactionTypeDto.Buy, 1m, 500m, "USD");
        var review = new InvestmentImportJobStatus(id, true, 0, 0, 0, 0, [], [new(trade, 0)]);
        const string import = "/api/transactions/investment/import";
        using var handler = new RecordingHttpHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsolutePath.StartsWith(import, StringComparison.Ordinal)
                ? JsonContent.Create(Volatile.Read(ref isComplete) ? review : review with { IsComplete = false, Conflicts = [] })
                : JsonContent.Create(Array.Empty<int>())
        });
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "investment"));
        var file = new Mock<IBrowserFile>();
        const string csv = "Date,Instrument,Side,Quantity,Unit price,Currency\n2026-03-16,CSPX,Buy,1,500,USD\n";
        file.SetupGet(x => x.Name).Returns("statement.csv");
        file.SetupGet(x => x.Size).Returns(csv.Length);
        file.Setup(x => x.OpenReadStream(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns(() => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)));
        await cut.InvokeAsync(() => cut.FindComponent<ImportCsvFileStep>().Instance.OnFilesChanged.InvokeAsync(new InputFileChangeEventArgs([file.Object])));
        Task ClickButton(string text) => cut.InvokeAsync(() =>
            cut.FindAll("button").Single(button => button.TextContent.Trim() == text).ClickAsync(new()));
        await ClickButton("Continue to mapping");
        var importing = ClickButton("Begin import");
        cut.WaitForAssertion(() => Assert.NotNull(context.Services.GetRequiredService<ImportReviewSession>().Investment));

        var navigation = context.Services.GetRequiredService<NavigationManager>();
        await cut.InvokeAsync(() => navigation.NavigateTo("/Transactions"));
        Assert.EndsWith("/Transactions", navigation.Uri);

        cut.Render(p => p.Add(x => x.Kind, "unknown"));
        await importing;
        Volatile.Write(ref isComplete, true);
        cut.Render(p => p.Add(x => x.Kind, "investment"));
        cut.WaitForAssertion(() => Assert.Equal("Listed changes: adds 1", cut.Find("p[role=status]").TextContent));
        Assert.Contains("statement.csv", cut.Markup);
    }

    [Fact]
    public async Task InvestmentImportRecoveredByRefreshStatus_SavesTheSubmittedMapping()
    {
        var id = Guid.NewGuid();
        var running = new InvestmentImportJobStatus(id, false, 0, 0, 0, 0, [], []);
        const string import = "/api/transactions/investment/import";
        var status = $"{import}/jobs/{id}";
        var polls = 0;
        using var handler = new RecordingHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            import => new HttpResponseMessage(HttpStatusCode.Accepted) { Content = JsonContent.Create(running) },
            var path when path == status => Interlocked.Increment(ref polls) == 1
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(running with { IsComplete = true, Imported = 1 }) },
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<int>()) }
        });
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "investment"));
        var file = new Mock<IBrowserFile>();
        const string csv = "Date,Instrument,Side,Quantity,Unit price,Currency\n2026-03-16,CSPX,Buy,1,500,USD\n";
        file.SetupGet(x => x.Name).Returns("statement.csv");
        file.SetupGet(x => x.Size).Returns(csv.Length);
        file.Setup(x => x.OpenReadStream(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns(() => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)));
        await cut.InvokeAsync(() => cut.FindComponent<ImportCsvFileStep>().Instance.OnFilesChanged.InvokeAsync(new InputFileChangeEventArgs([file.Object])));

        AngleSharp.Dom.IElement Button(string text) => cut.FindAll("button").Single(button => button.TextContent.Trim() == text);
        await Button("Continue to mapping").ClickAsync(new());
        await Button("Begin import").ClickAsync(new());
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), button => button.TextContent.Trim() == "Refresh status"), TimeSpan.FromSeconds(10));
        Assert.DoesNotContain(handler.Requests, request => request.PathAndQuery.Contains("SaveMappings"));

        await Button("Refresh status").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Single(handler.Requests, request => request.PathAndQuery.Contains("SaveMappings")), TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("cash")]
    [InlineData("bond")]
    [InlineData("investment")]
    public async Task EveryStep_OffersAWayBackToTransactions(string kind)
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, kind));

        Assert.Equal("/Transactions", cut.FindComponent<PageHeader>().Instance.BackHref);
    }

    [Fact]
    public async Task AnUnknownKind_ShowsAnInfoAlertLinkingBack()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "unknown"));

        Assert.Empty(cut.FindComponents<ImportCurrencyEntriesComponent>());
        Assert.Equal("/Transactions", cut.Find(".mud-alert a").GetAttribute("href"));
    }

    [Fact]
    public async Task CashWizard_AsksForTheCurrencyAndKeepsContinueOffUntilAFileIsLoaded()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));

        cut.WaitForAssertion(() => Assert.Contains(DefaultCurrency.PLN.ShortName, cut.FindComponent<MudSelect<Currency>>().Markup));
        Assert.NotEmpty(cut.FindAll("[data-testid=import-currency]"));
        Assert.True(cut.FindAll("button").Single(button => button.TextContent.Contains("Continue to mapping")).HasAttribute("disabled"));
    }

    [Fact]
    public async Task CashWizard_WithoutACurrency_DoesNotCompleteStep1WhenAFileIsLoaded()
    {
        // No currencies load, so there is nothing to import into; a parsed file must not unlock the later steps.
        await using var context = CreateContext(new RecordingHttpHandler(request => request.RequestUri!.AbsolutePath == "/api/Currency/GetAll"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new List<Currency>()) }
            : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(Array.Empty<int>()) }));
        var cut = context.Render<TransactionsImportPage>(p => p.Add(x => x.Kind, "cash"));
        var file = new Mock<IBrowserFile>();
        file.SetupGet(x => x.Name).Returns("statement.csv");
        file.SetupGet(x => x.Size).Returns(40);
        file.Setup(x => x.OpenReadStream(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns(() => new MemoryStream("Date;Amount\n2026-01-01;5\n2026-01-02;6\n"u8.ToArray()));

        await cut.InvokeAsync(() => cut.FindComponent<ImportCsvFileStep>().Instance.OnFilesChanged.InvokeAsync(new InputFileChangeEventArgs([file.Object])));

        cut.WaitForAssertion(() => Assert.Contains("Select a currency before continuing.", cut.Markup));
    }

    private static BunitContext CreateContext() => CreateContext(RecordingHttpHandler.ForEntryForms());

    private static BunitContext CreateContext(RecordingHttpHandler handler)
    {
        var context = new BunitContext();
        context.AddStatusMessages();
        context.Services.AddScoped<ImportReviewSession>();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var http = handler.CreateClient();
        context.Services.AddSingleton(Mock.Of<ILoginService>());
        context.Services.AddSingleton(http);
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new BondDetailsHttpClient(http));
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        context.Services.AddSingleton(new BondTransactionsHttpClient(http));
        context.Services.AddSingleton(new InvestmentTradesHttpClient(http));
        context.Services.AddTransient<CashTransactionsHttpClient>();
        context.Services.AddTransient<CsvHeaderMappingHttpClient>();
        context.Services.AddScoped<CurrencyImportJobTracker>();
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        return context;
    }
}
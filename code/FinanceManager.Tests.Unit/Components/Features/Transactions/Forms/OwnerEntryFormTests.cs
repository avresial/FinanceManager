using Bunit;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Components.Crud;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Components.Crud;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Contracts.Transactions.Cash;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Forms;

/// <summary>The cash and bond entry forms without an account: they save through the owner routes.</summary>
[Trait("Category", "Unit")]
public class OwnerEntryFormTests
{
    // Mid-afternoon with seconds, well in the past so the not-in-the-future validation never fires: it is neither the old 01:00 default
    // nor a midnight that hides a wrong time or a date shift.
    private static readonly DateTime _now = new(2026, 3, 15, 14, 37, 45, DateTimeKind.Utc);
    private static readonly Regex _postingDateWithOffset = new("\"postingDate\":\"[^\"]+(Z|[+-]\\d\\d:\\d\\d)\"", RegexOptions.IgnoreCase);
    private static readonly JsonSerializerOptions _web = new(JsonSerializerDefaults.Web);
    private static readonly FinancialLabel _food = new() { Id = 5, Name = "Food" };
    private static readonly BondDetails _bond = new() { Id = 3, Name = "EDO1234", Type = default, Currency = DefaultCurrency.PLN };

    [Fact]
    public async Task AddCash_PostsTheSelectedCurrency_TheLabelsAndTheEnteredDate()
    {
        var handler = RecordingHttpHandler.ForEntryForms([_food], saved: CashItem());
        await using var context = CreateContext(handler);
        var cut = context.Render<AddCurrencyEntry>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input")));
        await cut.InvokeAsync(() => cut.FindComponent<MudSelect<Currency>>().Instance.ValueChanged.InvokeAsync(DefaultCurrency.USD));
        await cut.InvokeAsync(() => cut.FindComponent<MudTimePicker>().Instance.TimeChanged.InvokeAsync(TimeSpan.Zero));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Food").ClickAsync());
        cut.Instance.BalanceChange = -12.5m;
        cut.Instance.Description = "Lunch";
        var completed = 0;
        cut.Render(p => p.Add(x => x.ActionCompleted, () => completed++));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").ClickAsync());

        cut.WaitForAssertion(() => Assert.Equal(1, completed));
        var request = Assert.Single(handler.Requests, r => r.PathAndQuery == "/api/transactions/cash");
        var body = JsonSerializer.Deserialize<CreateCashEntryRequest>(request.Body, _web)!;
        Assert.Equal((DefaultCurrency.USD.Id, -12.5m, "Lunch"), (body.CurrencyId, body.ValueChange, body.Description));
        Assert.Equal([5], body.LabelIds);
        Assert.Equal(_now.ToLocalTime().Date, body.PostingDate.ToLocalTime());
    }

    [Fact]
    public async Task AddCash_DefaultsToTheLocalNow_TruncatedToTheMinute()
    {
        await using var context = CreateContext(RecordingHttpHandler.ForEntryForms([_food], saved: CashItem()));

        var cut = context.Render<AddCurrencyEntry>();

        var expected = _now.ToLocalTime();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("input"), input => input.GetAttribute("value") == expected.ToString("HH:mm")));
        Assert.Equal(expected.Date, cut.FindComponent<MudDatePicker>().Instance.Date);
        Assert.Equal(new TimeSpan(expected.Hour, expected.Minute, 0), cut.FindComponent<MudTimePicker>().Instance.Time);
    }

    [Fact]
    public async Task AddBond_DefaultsToTheLocalNow_TruncatedToTheMinute()
    {
        await using var context = CreateContext(RecordingHttpHandler.ForEntryForms([_food], [_bond], saved: BondItem()));

        var cut = context.Render<AddBondEntry>();

        var expected = _now.ToLocalTime();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("input"), input => input.GetAttribute("value") == expected.ToString("HH:mm")));
        Assert.Equal(expected.Date, cut.FindComponent<MudDatePicker>().Instance.Date);
        Assert.Equal(new TimeSpan(expected.Hour, expected.Minute, 0), cut.FindComponent<MudTimePicker>().Instance.Time);
    }

    [Fact]
    public async Task Redemption_SavesTheSelectedBondAndNegativeUnitsOnlyWhenSubmitted()
    {
        var handler = RecordingHttpHandler.ForEntryForms([], [_bond], saved: BondItem());
        await using var context = CreateContext(handler);
        var holding = new MaturedBondHoldingDto(_bond.Id, _bond.Name, 2.75m, new(2025, 5, 8));
        var cut = context.Render<AddBondEntry>(p => p.Add(x => x.Redemption, holding));
        cut.WaitForAssertion(() => Assert.Equal(-2.75m, cut.Instance.ValueChange));
        Assert.DoesNotContain(handler.Requests, r => r.Method != HttpMethod.Get);

        await cut.InvokeAsync(cut.Instance.Add);

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Post);
        Assert.Equal("/api/transactions/bonds", request.PathAndQuery);
        var body = JsonSerializer.Deserialize<SaveBondEntryRequest>(request.Body, _web)!;
        Assert.Equal((_bond.Id, -2.75m), (body.BondDetailsId, body.ValueChange));
        Assert.Equal(holding.MaturityDate, DateOnly.FromDateTime(body.PostingDate.ToLocalTime()));
    }

    [Fact]
    public async Task AddCash_PostsTheLocalTimeAsAnInstant_SoTheServerStoresItAsUtc()
    {
        var handler = RecordingHttpHandler.ForEntryForms([_food], saved: CashItem());
        await using var context = CreateContext(handler);
        var cut = context.Render<AddCurrencyEntry>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input")));
        await cut.InvokeAsync(() => cut.FindComponent<MudSelect<Currency>>().Instance.ValueChanged.InvokeAsync(DefaultCurrency.PLN));
        cut.Instance.BalanceChange = -1m;
        cut.Instance.Description = "Coffee";
        cut.Render();

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.PathAndQuery == "/api/transactions/cash");
        // A timestamp without an offset is read in the API host's local time, which shifts it when the host is in another zone.
        Assert.Matches(_postingDateWithOffset, request.Body);
        var body = JsonSerializer.Deserialize<CreateCashEntryRequest>(request.Body, _web)!;
        Assert.Equal(new DateTime(_now.Year, _now.Month, _now.Day, _now.Hour, _now.Minute, 0, DateTimeKind.Utc), body.PostingDate.ToUniversalTime());
    }

    [Fact]
    public async Task EditCash_SavedUnchanged_KeepsTheStoredInstant()
    {
        var handler = RecordingHttpHandler.ForEntryForms([_food], saved: CashItem());
        await using var context = CreateContext(handler);
        var entry = new CashEntry(42, new DateTime(2026, 11, 23, 10, 15, 30, DateTimeKind.Utc).AddMilliseconds(500), -3m) { Description = "Old", CurrencyId = DefaultCurrency.USD.Id };
        var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));
        cut.WaitForAssertion(() => Assert.Contains("Edit cash entry", cut.Markup));
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("input[readonly]"), input => input.GetAttribute("value") == DefaultCurrency.USD.ShortName));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        Assert.Matches(_postingDateWithOffset, request.Body);
        var body = JsonSerializer.Deserialize<UpdateCashEntryRequest>(request.Body, _web)!;
        Assert.Equal(entry.PostingDate, body.PostingDate.ToUniversalTime());
    }

    [Fact]
    public async Task EditBond_SavedUnchanged_KeepsTheStoredInstant()
    {
        var handler = RecordingHttpHandler.ForEntryForms([], [_bond], saved: BondItem());
        await using var context = CreateContext(handler);
        var entry = new BondEntry(9, new DateTime(2026, 11, 23, 10, 15, 30, DateTimeKind.Utc).AddMilliseconds(500), 2m, _bond.Id) { Description = "Old" };
        var cut = context.Render<UpdateBondEntry>(p => p.Add(x => x.BondEntry, entry));
        cut.WaitForAssertion(() => Assert.Contains("Edit bond entry", cut.Markup));
        cut.WaitForAssertion(() => Assert.Contains("EDO1234", cut.Markup));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        Assert.Matches(_postingDateWithOffset, request.Body);
        var body = JsonSerializer.Deserialize<SaveBondEntryRequest>(request.Body, _web)!;
        Assert.Equal(entry.PostingDate, body.PostingDate.ToUniversalTime());
    }

    [Fact]
    public async Task EditCash_PutsTheChangesToTheOwnerRoute_KeepingTheEntrysCurrency()
    {
        var handler = RecordingHttpHandler.ForEntryForms([_food], saved: CashItem());
        await using var context = CreateContext(handler);
        var entry = new CashEntry(42, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), -3m)
        {
            Description = "Old",
            CurrencyId = DefaultCurrency.USD.Id,
        };
        var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));
        cut.WaitForAssertion(() => Assert.Contains("Edit cash entry", cut.Markup));
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("input[readonly]"), input => input.GetAttribute("value") == DefaultCurrency.USD.ShortName));
        await cut.InvokeAsync(() => cut.FindComponents<MudTextField<string>>().Single(t => t.Instance.Label == "Description").Instance.ValueChanged.InvokeAsync("New"));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        Assert.Equal("/api/transactions/cash/42", request.PathAndQuery);
        var body = JsonSerializer.Deserialize<UpdateCashEntryRequest>(request.Body, _web)!;
        Assert.Equal((-3m, "New"), (body.ValueChange, body.Description));
        Assert.Equal(entry.PostingDate, body.PostingDate.ToUniversalTime());
    }

    [Fact]
    public async Task EditCash_CanChangeDirectionWithoutRetypingTheAmount()
    {
        var handler = RecordingHttpHandler.ForEntryForms([_food], saved: CashItem());
        await using var context = CreateContext(handler);
        var entry = new CashEntry(42, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), -12.50m)
        {
            CurrencyId = DefaultCurrency.PLN.Id,
            Description = "Sample purchase",
            Labels = [_food]
        };
        var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));

        Assert.Equal("decimal", cut.Find("input[data-testid=entry-amount]").GetAttribute("inputmode"));
        Assert.Equal("true", cut.FindAll("button").Single(button => button.TextContent.Trim() == "Spent").GetAttribute("aria-checked"));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Received").ClickAsync());
        await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        var body = JsonSerializer.Deserialize<UpdateCashEntryRequest>(request.Body, _web)!;
        Assert.Equal(12.50m, body.ValueChange);
        Assert.Equal([5], body.LabelIds);
    }

    [Fact]
    public async Task EditCash_StripsAPastedMinusEvenWhenTheMagnitudeStaysTheSame()
    {
        var handler = RecordingHttpHandler.ForEntryForms([], saved: CashItem());
        await using var context = CreateContext(handler);
        var entry = new CashEntry(42, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), 12m)
        {
            CurrencyId = DefaultCurrency.PLN.Id,
            Description = "Sample payout"
        };
        var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));

        await cut.InvokeAsync(() => cut.Find("input[data-testid=entry-amount]").InputAsync("-12"));
        Assert.Equal("12", cut.FindComponents<MudTextField<string>>().Single(field => field.Instance.Label == "Amount").Instance.GetState(x => x.Text));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        Assert.Equal(-12m, JsonSerializer.Deserialize<UpdateCashEntryRequest>(request.Body, _web)!.ValueChange);
    }

    [Fact]
    public async Task EditCash_KeepsADescriptionLongerThanTheLimit_WhenAnotherFieldChanges()
    {
        var handler = RecordingHttpHandler.ForEntryForms([], saved: CashItem());
        await using var context = CreateContext(handler);
        var description = new string('a', 600) + "\nsecond line";
        var entry = new CashEntry(42, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), -3m) { Description = description, CurrencyId = DefaultCurrency.PLN.Id };
        var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));

        await cut.InvokeAsync(() => cut.Find("input[data-testid=entry-amount]").InputAsync("4"));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        var body = JsonSerializer.Deserialize<UpdateCashEntryRequest>(request.Body, _web)!;
        Assert.Equal((-4m, description), (body.ValueChange, body.Description));
    }

    [Theory]
    [InlineData("Lunch\nwith a friend", "TEXTAREA")]
    [InlineData("Lunch", "INPUT")]
    public async Task EditCash_KeepsLineBreaksEditable(string description, string element)
    {
        await using var context = CreateContext(RecordingHttpHandler.ForEntryForms([], saved: CashItem()));
        var entry = new CashEntry(42, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), -3m) { Description = description, CurrencyId = DefaultCurrency.PLN.Id };

        var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));

        // A browser strips line breaks from an input's value, but not from a text area's.
        Assert.Equal(element, cut.Find("[placeholder='What was it for?']").TagName);
    }

    [Fact]
    public async Task EditBond_CanChangeDirectionWithoutRetypingTheUnits()
    {
        var handler = RecordingHttpHandler.ForEntryForms([], [_bond], saved: BondItem());
        await using var context = CreateContext(handler);
        var entry = new BondEntry(9, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), 2m, _bond.Id) { Description = "First line\nsecond line" };
        var cut = context.Render<UpdateBondEntry>(p => p.Add(x => x.BondEntry, entry));
        cut.WaitForAssertion(() => Assert.Contains("EDO1234", cut.Markup));
        Assert.Equal("TEXTAREA", cut.Find("[placeholder=Optional]").TagName);

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Redeemed").ClickAsync());
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        var body = JsonSerializer.Deserialize<SaveBondEntryRequest>(request.Body, _web)!;
        Assert.Equal((-2m, entry.Description), (body.ValueChange, body.Description));
    }

    [Theory]
    [InlineData("-1234.5", "1234,5")]
    [InlineData("1234567.89", "1234567,89")]
    [InlineData("-1000", "1000")]
    public async Task EditCash_InACommaCulture_ShowsAndSavesTheStoredAmount(string stored, string shown)
    {
        var amount = decimal.Parse(stored, CultureInfo.InvariantCulture);
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
        try
        {
            var handler = RecordingHttpHandler.ForEntryForms([], saved: CashItem());
            await using var context = CreateContext(handler);
            var entry = new CashEntry(42, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), amount) { Description = "Sample", CurrencyId = DefaultCurrency.PLN.Id };
            var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));
            Assert.Equal(shown, cut.Find("input[data-testid=entry-amount]").GetAttribute("value"));

            await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Save").ClickAsync());

            var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
            Assert.Equal(amount, JsonSerializer.Deserialize<UpdateCashEntryRequest>(request.Body, _web)!.ValueChange);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public async Task EditCash_ShowsTheLocalTimeTheRowShows()
    {
        await using var context = CreateContext(RecordingHttpHandler.ForEntryForms([_food], saved: CashItem()));
        var entry = new CashEntry(42, new DateTime(2026, 11, 23, 0, 0, 0, DateTimeKind.Utc), -3m) { Description = "Old", CurrencyId = DefaultCurrency.USD.Id };

        var cut = context.Render<UpdateCurrencyEntry>(p => p.Add(x => x.CashEntry, entry));

        // Rows show PostingDate.ToLocalTime(); an edit form that showed the raw UTC hour would disagree with the row it came from.
        var shown = entry.PostingDate.ToLocalTime().ToString("HH:mm");
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("input"), input => input.GetAttribute("value") == shown));
    }

    [Fact]
    public async Task AddBond_PostsTheSelectedBond()
    {
        var handler = RecordingHttpHandler.ForEntryForms([_food], [_bond], saved: BondItem());
        await using var context = CreateContext(handler);
        var cut = context.Render<AddBondEntry>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input")));
        await cut.InvokeAsync(() => cut.FindComponent<MudSelect<BondDetails>>().Instance.ValueChanged.InvokeAsync(_bond));
        await cut.InvokeAsync(() => cut.FindComponent<MudTimePicker>().Instance.TimeChanged.InvokeAsync(TimeSpan.Zero));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Food").ClickAsync());
        cut.Instance.ValueChange = 4m;
        cut.Render();

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.PathAndQuery == "/api/transactions/bonds");
        var body = JsonSerializer.Deserialize<SaveBondEntryRequest>(request.Body, _web)!;
        Assert.Equal((3, 4m), (body.BondDetailsId, body.ValueChange));
        Assert.Equal([5], body.LabelIds);
    }

    [Fact]
    public async Task EditBond_PutsTheChangesToTheOwnerRoute()
    {
        var handler = RecordingHttpHandler.ForEntryForms([], [_bond], saved: BondItem());
        await using var context = CreateContext(handler);
        var entry = new BondEntry(9, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), 2m, _bond.Id) { Description = "Old" };
        var cut = context.Render<UpdateBondEntry>(p => p.Add(x => x.BondEntry, entry));
        cut.WaitForAssertion(() => Assert.Contains("Edit bond entry", cut.Markup));
        cut.WaitForAssertion(() => Assert.Contains("EDO1234", cut.Markup));

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").ClickAsync());

        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        Assert.Equal("/api/transactions/bonds/9", request.PathAndQuery);
        var body = JsonSerializer.Deserialize<SaveBondEntryRequest>(request.Body, _web)!;
        Assert.Equal((3, 2m), (body.BondDetailsId, body.ValueChange));
    }

    private static CurrencyTransactionLogItemDto CashItem() => new(1, DateTime.UtcNow, -1m, "x", 0, "PLN", null, []);

    private static BondTransactionLogItemDto BondItem() => new(1, DateTime.UtcNow, 1m, "x", 3, "PLN", "EDO1234", []);

    private static BunitContext CreateContext(RecordingHttpHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var http = handler.CreateClient();
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new FinancialLabelHttpClient(http));
        context.Services.AddSingleton(new BondDetailsHttpClient(http));
        context.Services.AddSingleton(new CashTransactionsHttpClient(http));
        context.Services.AddSingleton(new BondTransactionsHttpClient(http));
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(_now));
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        return context;
    }
}
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.MoneyFlow.Controllers;

[Trait("Category", "Integration")]
public class WealthHistoryControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider), IDisposable
{
    private TestDatabase _testDatabase = null!;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _testDatabase = new TestDatabase();
        if (services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)) is ServiceDescriptor descriptor)
            services.Remove(descriptor);
        services.AddSingleton(_testDatabase.Context);
    }

    [Fact]
    public async Task EachUserGetsOnlyTheirOwnAnswer()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = DateTime.UtcNow.Date.AddYears(-3);
        // User 1 paid a debt off long ago, user 2 only ever had cash, user 3 has nothing.
        _testDatabase.Context.CurrencyEntries.AddRange(Cash(1, day, -100m), Cash(1, day.AddDays(1), 100m), Cash(2, day, 50m));
        await _testDatabase.Context.SaveChangesAsync(ct);
        var client = new WealthHistoryHttpClient(Client);

        Authorize("First", 1, UserRole.User);
        Assert.Equal(new WealthHistory(false, true), await client.GetAsync(1, ct));
        await AssertForbidden(2);

        Authorize("Second", 2, UserRole.User);
        Assert.Equal(new WealthHistory(true, false), await client.GetAsync(2, ct));
        await AssertForbidden(1);

        Authorize("Third", 3, UserRole.User);
        Assert.Equal(new WealthHistory(false, false), await client.GetAsync(3, ct));

        async Task AssertForbidden(int userId) => Assert.Equal(HttpStatusCode.Forbidden,
            (await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(userId, ct))).StatusCode);
    }

    [Fact]
    public async Task WithoutASession_IsUnauthorized()
    {
        Client.DefaultRequestHeaders.Authorization = null;

        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("api/WealthHistory/1", TestContext.Current.CancellationToken)).StatusCode);
    }

    private static CashEntry Cash(int userId, DateTime date, decimal change) => new(0, date, change) { UserId = userId, CurrencyId = DefaultCurrency.PLN.Id };

    public override void Dispose()
    {
        base.Dispose();
        _testDatabase?.Dispose();
        GC.SuppressFinalize(this);
    }
}
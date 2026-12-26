using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Tests.Integration.Shared;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Assets.Controllers;

[Trait("Category", "Integration")]
public sealed class MissingPriceControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _url = "api/admin/assets/prices/missing/2026-09";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task OnlyAdminsCanReadOrChangeMissingPrices(bool signedIn, HttpStatusCode expected)
    {
        if (signedIn) Authorize("user", 2, UserRole.User);
        else ClearAuthorization();

        using var read = await Client.GetAsync(_url, Ct);
        using var write = await Client.PutAsJsonAsync(_url + "/decisions",
            new MissingPriceDecisions(true, [new("XNAS", new(2026, 9, 1))], []), Ct);
        Assert.Equal(expected, read.StatusCode);
        Assert.Equal(expected, write.StatusCode);
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("2026-9")]
    [InlineData("9999-12")]
    public async Task InvalidMonthIsBadRequest(string month)
    {
        Authorize("admin", 1, UserRole.Admin);
        using var read = await Client.GetAsync($"api/admin/assets/prices/missing/{month}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, read.StatusCode);
    }

    [Fact]
    public async Task AdminCanReadTheMonthlyContract()
    {
        Authorize("admin", 1, UserRole.Admin);
        var result = await Client.GetFromJsonAsync<MissingPriceMonth>("api/admin/assets/prices/missing/2000-01", Ct);
        Assert.NotNull(result);
        Assert.Empty(result.Groups);
        Assert.Empty(result.Listings);
        Assert.Empty(result.Closures);
        Assert.Empty(result.AcceptedDays);
    }

    [Fact]
    public async Task TooManyDecisionsAreRefusedBeforeAccessingTargets()
    {
        Authorize("admin", 1, UserRole.Admin);
        using var response = await Client.PutAsJsonAsync(_url + "/decisions", new MissingPriceDecisions(true, [],
            [.. Enumerable.Range(1, MissingPriceDecisions.MaxRows + 1).Select(id =>
                new AcceptedPriceDay(id, new(2026, 9, 1)))]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("10000", await response.Content.ReadAsStringAsync(Ct));
    }
}
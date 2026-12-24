using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared.Charting;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.HttpClients;

[Trait("Category", "Unit")]
public class AdministrationUsersHttpClientTests
{
    [Fact]
    public async Task GetTotalTrackedMoney_PreservesDecimalAmount()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(3000000000.25m)
        });
        Assert.Equal(3000000000.25m, await client.GetTotalTrackedMoney());
    }

    [Fact]
    public async Task GetTotalTrackedMoney_Failure_ReturnsNoUsableResponse()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        Assert.Null(await client.GetTotalTrackedMoney());
    }

    [Fact]
    public async Task GetUsersCount_Success_ReturnsCount()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(5)
        });

        Assert.Equal(5, await client.GetUsersCount());
    }

    [Fact]
    public async Task GetUsersCount_GenuinelyZero_ReturnsZero()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(0)
        });

        Assert.Equal(0, await client.GetUsersCount());
    }

    [Fact]
    public async Task GetUsersCount_FailedRequest_ReturnsNull()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // The admin dashboard snapshot surface relies on null to mean "no usable response" so a failed
        // refresh keeps the painted count instead of overwriting it with a fake zero.
        Assert.Null(await client.GetUsersCount());
    }

    [Fact]
    public async Task GetDailyActiveUsers_Success_ReturnsData()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new List<ChartEntryModel> { new(new DateTime(2026, 10, 1), 4) })
        });

        Assert.Equal(4, (await client.GetDailyActiveUsers()).Single().Value);
    }

    [Fact]
    public async Task GetDailyActiveUsers_FailedRequest_Throws()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<HttpRequestException>(client.GetDailyActiveUsers);
    }

    [Fact]
    public async Task GetDailyActiveUsers_NullBody_Throws()
    {
        var client = CreateClient(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create((List<ChartEntryModel>?)null)
        });

        await Assert.ThrowsAsync<InvalidOperationException>(client.GetDailyActiveUsers);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "", true, null)]
    [InlineData(HttpStatusCode.Conflict, "The last administrator stays.", false, "The last administrator stays.")]
    [InlineData(HttpStatusCode.Conflict, "\"The last administrator stays.\"", false, "The last administrator stays.")]
    [InlineData(HttpStatusCode.Conflict, "", false, null)]
    [InlineData(HttpStatusCode.InternalServerError, "Stack trace", false, null, true)]
    [InlineData(HttpStatusCode.GatewayTimeout, "", false, null, true)]
    [InlineData(HttpStatusCode.BadRequest, "Details", false, null)]
    [InlineData(HttpStatusCode.Forbidden, "", false, null)]
    public async Task Changes_TellWhetherTheyWereSaved_AndTheReasonOfARefusal(HttpStatusCode status, string body, bool isSaved, string? reason, bool isUnknown = false)
    {
        AdministrationUsersHttpClient Client() => CreateClient(new HttpResponseMessage(status) { Content = new StringContent(body) });

        Assert.Equal(new(isSaved, reason, isUnknown), await Client().Remove(7));
        Assert.Equal(new(isSaved, reason, isUnknown), await Client().UpdateRole(7, UserRole.Admin));
        Assert.Equal(new(isSaved, reason, isUnknown), await Client().UpdatePassword(7, "Invented123"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changes_WithoutAnAnswer_AreUnknown(bool isTimeout)
    {
        Exception failure = isTimeout ? new TaskCanceledException("Too slow.") : new HttpRequestException("No connection.");
        var client = new AdministrationUsersHttpClient(new HttpClient(new NoAnswerHandler(failure)) { BaseAddress = new Uri("http://localhost/") });
        Assert.Equal(new(false, null, true), await client.Remove(7));
    }

    private static AdministrationUsersHttpClient CreateClient(HttpResponseMessage response) =>
        new(new HttpClient(new StubHandler(response)) { BaseAddress = new Uri("http://localhost/") });

    private sealed class NoAnswerHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw failure;
    }

    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response);
    }
}
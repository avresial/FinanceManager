using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using System.Net;
using System.Text;

namespace FinanceManager.Tests.Unit.Components.Features.Identity;

[Trait("Category", "Unit")]
public sealed class UserHttpClientTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK, "true", AddUserStatus.Created)]
    [InlineData(HttpStatusCode.BadRequest, """{"errors":{"FirstName":["Too long."]}}""", AddUserStatus.Failed)]
    [InlineData(HttpStatusCode.BadRequest, """{"title":"Bad Request"}""", AddUserStatus.Failed)]
    [InlineData(HttpStatusCode.Conflict, "", AddUserStatus.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, "", AddUserStatus.Failed)]
    public async Task AddUser_ReadsTheStatus(HttpStatusCode status, string body, AddUserStatus expected)
    {
        var result = await AddUser(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task AddUser_WhenRateLimited_ReadsRetryAfter()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new(TimeSpan.FromSeconds(42));

        var result = await AddUser(response);

        Assert.Equal(AddUserStatus.RateLimited, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(42), result.RetryAfter);
    }

    private static async Task<AddUserResult> AddUser(HttpResponseMessage response)
    {
        using var client = new HttpClient(new StubHandler(response)) { BaseAddress = new Uri("https://example.invalid/") };

        return await new UserHttpClient(client).AddUser(new AddUser("example@example.invalid", "example-password", PricingLevel.Free));
    }

    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response);
    }
}
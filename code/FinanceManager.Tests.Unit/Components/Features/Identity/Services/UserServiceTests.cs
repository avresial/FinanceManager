using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Identity.Services;

[Trait("Category", "Unit")]
public class UserServiceTests
{
    [Fact]
    public async Task GetUser_ConcurrentCallsForSameUser_ShareOneRequest()
    {
        var gate = new TaskCompletionSource();
        var handler = new RequestCountingHandler(UserFor, gate.Task);
        var service = CreateService(handler);

        var first = service.GetUser(7);
        var second = service.GetUser(7);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, handler.GetCount("/api/User/Get/7"));
        Assert.Equal(7, (await second)!.UserId);
    }

    [Fact]
    public async Task GetUser_SequentialCalls_FetchFreshData()
    {
        var handler = new RequestCountingHandler(UserFor);
        var service = CreateService(handler);

        await service.GetUser(7);
        await service.GetUser(7);

        // Only concurrent requests are shared; completed results are never cached.
        Assert.Equal(2, handler.GetCount("/api/User/Get/7"));
    }

    [Fact]
    public async Task GetUser_ConcurrentCallsForDifferentUsers_AreNotShared()
    {
        var gate = new TaskCompletionSource();
        var handler = new RequestCountingHandler(UserFor, gate.Task);
        var service = CreateService(handler);

        var first = service.GetUser(7);
        var second = service.GetUser(8);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(7, (await first)!.UserId);
        Assert.Equal(8, (await second)!.UserId);
    }

    [Fact]
    public async Task Delete_Refused_PassesTheServersReasonOn()
    {
        var service = CreateService(new ChangeHandler(HttpStatusCode.Conflict));

        var delete = await Assert.ThrowsAsync<AdministratorProtectedException>(() => service.Delete(7));

        Assert.Equal("Invented reason.", delete.Message);
    }

    [Fact]
    public async Task Delete_OtherFailure_ReturnsFalse()
    {
        var service = CreateService(new ChangeHandler(HttpStatusCode.InternalServerError));

        Assert.False(await service.Delete(7));
    }

    [Fact]
    public async Task UpdatePassword_TellsARefusalApartFromAFailure()
    {
        Assert.True(await CreateService(new ChangeHandler(HttpStatusCode.OK)).UpdatePassword(7, "demo new password", "demo"));
        Assert.False(await CreateService(new ChangeHandler(HttpStatusCode.BadRequest)).UpdatePassword(7, "demo new password", "demo"));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateService(new ChangeHandler(HttpStatusCode.ServiceUnavailable)).UpdatePassword(7, "demo new password", "demo"));
    }

    private static object UserFor(string path) => new User
    {
        UserId = int.Parse(path[(path.LastIndexOf('/') + 1)..]),
        Login = "user",
        CreationDate = DateTime.UtcNow,
    };

    private static UserService CreateService(HttpMessageHandler handler) =>
        new(new UserHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }),
            NullLogger<UserService>.Instance);

    private sealed class ChangeHandler(HttpStatusCode changeStatus) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(UserFor(request.RequestUri!.AbsolutePath)) }
                : new HttpResponseMessage(changeStatus) { Content = new StringContent("Invented reason.") });
    }
}
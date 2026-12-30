using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Components.Features.Identity.HttpClients;

public class UserHttpClient(HttpClient httpClient)
{
    public async Task<List<ConnectedApp>> GetConnectedAppsAsync() =>
        await httpClient.GetFromJsonAsync<List<ConnectedApp>>("api/connected-apps") ?? throw new JsonException();

    public async Task DisconnectAsync(string id)
    {
        using var response = await httpClient.DeleteAsync($"api/connected-apps/{Uri.EscapeDataString(id)}");
        if (response.StatusCode != HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
    }

    public async Task<AddUserResult> AddUser(AddUser addUser)
    {
        using var response = await httpClient.PostAsJsonAsync($"{httpClient.BaseAddress}api/User/Add", addUser);
        if (response.IsSuccessStatusCode) return AddUserResult.Created();

        return response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => AddUserResult.RateLimited(response.GetRetryAfter()),
            HttpStatusCode.BadRequest => await ReadRefusal(response),
            _ => AddUserResult.Failed(),
        };
    }

    // A validation problem names the refused fields after the properties of AddUser.
    private static async Task<AddUserResult> ReadRefusal(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (problem.ValueKind != JsonValueKind.Object || !problem.TryGetProperty("errors", out var errors))
            return AddUserResult.Failed();

        string? Reason(string field) => errors.TryGetProperty(field, out var messages)
            ? string.Join(" ", messages.EnumerateArray().Select(message => message.GetString()))
            : null;

        var email = Reason(nameof(Domain.Identity.Commands.AddUser.UserName));
        var password = Reason(nameof(Domain.Identity.Commands.AddUser.Password));

        return email is null && password is null ? AddUserResult.Failed() : AddUserResult.Refused(email, password);
    }

    public Task<User?> GetUser(int id) => httpClient.GetFromJsonAsync<User>($"{httpClient.BaseAddress}api/User/Get/{id}");

    public Task<RecordCapacity?> GetRecordCapacity(int userId) => httpClient.GetFromJsonAsync<RecordCapacity>($"{httpClient.BaseAddress}api/User/GetRecordCapacity/{userId}");

    /// <exception cref="AdministratorProtectedException">The server refused; the message is its reason.</exception>
    public async Task<bool> Delete(int userId)
    {
        var response = await httpClient.DeleteAsync($"{httpClient.BaseAddress}api/User/Delete/{userId}");
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new AdministratorProtectedException((await response.Content.ReadAsStringAsync()).Trim('"'));
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdatePassword(UpdatePassword updatePassword)
    {
        using var response = await httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/User/UpdatePassword/", updatePassword);
        if (response.StatusCode == HttpStatusCode.BadRequest) return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<bool> UpdatePreferredCurrency(UpdatePreferredCurrency updatePreferredCurrency)
    {
        var response = await httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/User/UpdatePreferredCurrency/", updatePreferredCurrency);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdatePreferredBenchmark(UpdatePreferredBenchmark updatePreferredBenchmark)
    {
        var response = await httpClient.PutAsJsonAsync(
            $"{httpClient.BaseAddress}api/User/UpdatePreferredBenchmark/",
            updatePreferredBenchmark);
        return response.IsSuccessStatusCode;
    }
}
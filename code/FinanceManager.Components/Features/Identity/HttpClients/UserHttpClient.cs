using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Identity.HttpClients;

/// <summary>
/// <see cref="Delete"/> and <see cref="UpdateRole"/> throw <see cref="AdministratorProtectedException"/> with the server's reason
/// when it refuses the change, and return <c>false</c> on any other failure.
/// </summary>
public class UserHttpClient(HttpClient httpClient)
{
    public async Task<bool> AddUser(AddUser addUser)
    {
        var response = await httpClient.PostAsJsonAsync($"{httpClient.BaseAddress}api/User/Add", addUser);
        return response.IsSuccessStatusCode;
    }

    public Task<User?> GetUser(int id) => httpClient.GetFromJsonAsync<User>($"{httpClient.BaseAddress}api/User/Get/{id}");

    public Task<RecordCapacity?> GetRecordCapacity(int userId) => httpClient.GetFromJsonAsync<RecordCapacity>($"{httpClient.BaseAddress}api/User/GetRecordCapacity/{userId}");

    public async Task<bool> Delete(int userId)
    {
        var response = await httpClient.DeleteAsync($"{httpClient.BaseAddress}api/User/Delete/{userId}");
        await ThrowIfRefused(response);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdatePassword(UpdatePassword updatePassword)
    {
        var response = await httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/User/UpdatePassword/", updatePassword);
        return response.IsSuccessStatusCode;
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

    public async Task<bool> UpdateRole(UpdateUserRole updateUserRole)
    {
        var response = await httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/User/UpdateUserRole/", updateUserRole);
        await ThrowIfRefused(response);
        return response.IsSuccessStatusCode;
    }

    private static async Task ThrowIfRefused(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new AdministratorProtectedException((await response.Content.ReadAsStringAsync()).Trim('"'));
    }
}
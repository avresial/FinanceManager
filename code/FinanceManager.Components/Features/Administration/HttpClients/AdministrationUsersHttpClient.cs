using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Domain.Administration.Users;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared.Charting;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Administration.HttpClients;

public class AdministrationUsersHttpClient(HttpClient httpClient)
{
    public async Task<List<ChartEntryModel>> GetNewUsersDaily()
    {
        // Failures must reach the coordinator so they cannot overwrite a painted snapshot with an empty series.
        return await httpClient.GetFromJsonAsync<List<ChartEntryModel>>($"{httpClient.BaseAddress}api/AdministrationUsers/GetNewUsersDaily")
            ?? throw new InvalidOperationException("The new users response was empty.");
    }

    public async Task<List<ChartEntryModel>> GetDailyActiveUsers()
    {
        // Failures must reach the coordinator so they cannot overwrite a painted snapshot with an empty series.
        return await httpClient.GetFromJsonAsync<List<ChartEntryModel>>($"{httpClient.BaseAddress}api/AdministrationUsers/GetDailyActiveUsers")
            ?? throw new InvalidOperationException("The daily active users response was empty.");
    }

    public Task<TrackedMoneySummary?> GetTrackedMoneySummary() =>
        httpClient.GetFromJsonAsync<TrackedMoneySummary>($"{httpClient.BaseAddress}api/AdministrationUsers/GetTrackedMoneySummary");

    public async Task<decimal?> GetTotalTrackedMoney()
    {
        try
        {
            return await httpClient.GetFromJsonAsync<decimal?>($"{httpClient.BaseAddress}api/AdministrationUsers/GetTotalTrackedMoney");
        }
        catch
        {
            return null;
        }
    }

    public async Task<int?> GetUsersCount()
    {
        try
        {
            return await httpClient.GetFromJsonAsync<int>($"{httpClient.BaseAddress}api/AdministrationUsers/GetUsersCount");
        }
        catch
        {
            // Null means no usable response came back; a genuine zero is returned as data. The admin
            // dashboard snapshot surface relies on that distinction to keep stale content on failure.
            return null;
        }
    }

    public async Task<List<UserDetails>> GetUsers(int recordIndex, int recordsCount)
    {
        var response = await httpClient.GetAsync($"{httpClient.BaseAddress}api/AdministrationUsers/GetUsers/{recordIndex}/{recordsCount}");

        // An out-of-range page is a valid "no users" answer; other failures surface so the page can show an error.
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            return [];

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<UserDetails>>()
            ?? throw new InvalidOperationException("The users response was empty.");
    }

    public Task<AdminSaveResult> UpdateRole(int userId, UserRole role) =>
        Save(() => httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/User/UpdateUserRole", new UpdateUserRole(userId, role)));

    public Task<AdminSaveResult> UpdatePassword(int userId, string password) =>
        Save(() => httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/User/UpdatePassword", new UpdatePassword(userId, password)));

    public Task<AdminSaveResult> Remove(int userId) =>
        Save(() => httpClient.DeleteAsync($"{httpClient.BaseAddress}api/User/Delete/{userId}"));

    private static async Task<AdminSaveResult> Save(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            using var response = await send();
            return await AdminSaveResult.From(response);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // The request can have arrived although the answer did not.
            return new(false, IsUnknown: true);
        }
    }
}
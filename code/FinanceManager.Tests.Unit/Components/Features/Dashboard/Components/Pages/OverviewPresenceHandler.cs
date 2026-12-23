using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Pages;

/// <summary>Answers whether the user has assets or liabilities now, and the history that is read when they have none.</summary>
internal sealed class OverviewPresenceHandler(bool hasNow = true, decimal[]? history = null, bool failHistory = false) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.AbsolutePath.Contains("/Has", StringComparison.Ordinal)) return Json(hasNow);
        if (failHistory) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        return Json((history ?? []).Select((value, i) => new { DateTime = new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc), Value = value }));
    }

    private static Task<HttpResponseMessage> Json<T>(T value) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(value) });
}
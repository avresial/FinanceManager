using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Pages;

/// <summary>Answers whether the user has any transaction.</summary>
internal sealed class OverviewPresenceHandler(bool hasTransactions = true, bool fail = false) : HttpMessageHandler
{
    /// <summary>What the server answers from now on, so a test can add a transaction later.</summary>
    public bool HasTransactions { get; set; } = hasTransactions;

    public List<string> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!.AbsolutePath);
        return Task.FromResult(fail
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(HasTransactions) });
    }
}
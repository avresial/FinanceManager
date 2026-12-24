using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Models;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Moq;
using Moq.Protected;
using System.Net;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Bonds.HttpClients;

[Trait("Category", "Unit")]
public class BondDetailsHttpClientTests
{
    private readonly Mock<HttpMessageHandler> _api = new();

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "In use.", BondSaveOutcome.Refused, "In use.")]
    [InlineData(HttpStatusCode.Conflict, "", BondSaveOutcome.Refused, null)]
    [InlineData(HttpStatusCode.BadRequest, "Details for nobody.", BondSaveOutcome.Refused, null)]
    [InlineData(HttpStatusCode.NotFound, "", BondSaveOutcome.Missing, null)]
    [InlineData(HttpStatusCode.NoContent, "", BondSaveOutcome.Saved, null)]
    [InlineData(HttpStatusCode.OK, "<html>", BondSaveOutcome.Unconfirmed, null)]
    public async Task Save_TellsHowItEnded(HttpStatusCode status, string body, BondSaveOutcome outcome, string? reason)
    {
        Setup().ReturnsAsync(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        var result = await Create().Delete(7, "v1", TestContext.Current.CancellationToken);
        Assert.Equal((outcome, reason), (result.Outcome, result.Reason));
    }

    [Fact]
    public async Task Save_WithoutAnAnswer_IsUnconfirmed()
    {
        Setup().ThrowsAsync(new HttpRequestException("Unreachable."));
        var result = await Create().UpdateCalculationMethod(7, "v1", 8, new BondCalculationMethod { DateValue = "2027-01-01", Rate = 0.05m }, TestContext.Current.CancellationToken);
        Assert.Equal(BondSaveOutcome.Unconfirmed, result.Outcome);
    }

    private Moq.Language.Flow.ISetup<HttpMessageHandler, Task<HttpResponseMessage>> Setup() =>
        _api.Protected().Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());

    private BondDetailsHttpClient Create() => new(new HttpClient(_api.Object) { BaseAddress = new("http://localhost/") });
}
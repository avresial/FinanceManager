using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.MoneyFlow.HttpClients;

[Trait("Category", "Unit")]
public class TransactionLogHttpClientRangeChangeTests
{
    private static readonly DateTime _start = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SendsTheRangeAndTheFeedsFilters_WithoutPagingParameters_AndReadsTheLines()
    {
        List<TransactionRangeChangeDto> lines = [new(TransactionKindDto.Investment, "USD", -10m, 2)];
        using var handler = new StubHandler(request =>
        {
            Assert.Equal("/api/TransactionLog/RangeChange/7", request.RequestUri!.AbsolutePath);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal(_start.ToString("O", CultureInfo.InvariantCulture), query["start"].ToString());
            Assert.Equal(_start.AddDays(90).ToString("O", CultureInfo.InvariantCulture), query["end"].ToString());
            Assert.Equal(["Cash", "Investment"], query["kinds"].ToArray());
            Assert.Equal(["USD", "PLN"], query["currencies"].ToArray());
            Assert.Equal("Café & co", query["search"].ToString());
            Assert.Equal("Out", query["direction"].ToString());
            Assert.Equal(["Groceries", "Rent"], query["labels"].ToArray());
            Assert.False(query.ContainsKey("pageSize"));
            Assert.False(query.ContainsKey("cursorDate"));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(lines) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };

        var result = await new TransactionLogHttpClient(http).GetRangeChange(7, new(_start, _start.AddDays(90), 2,
            new TransactionLogCursor(_start, TransactionKind.Cash, 5), [TransactionKind.Cash, TransactionKind.Investment], ["USD", "PLN"], "Café & co", TransactionFlow.Out, ["Groceries", "Rent"]),
            TestContext.Current.CancellationToken);

        Assert.Equal(lines, result);
    }

    [Fact]
    public async Task ThrowsOnAFailedRequest_SoTheCardKeepsItsSnapshotInsteadOfShowingNothing()
    {
        using var handler = new StubHandler(_ => new(HttpStatusCode.InternalServerError));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new TransactionLogHttpClient(http).GetRangeChange(7, new(_start, _start), TestContext.Current.CancellationToken));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
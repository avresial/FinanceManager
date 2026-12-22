using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.MoneyFlow.HttpClients;

[Trait("Category", "Unit")]
public class TransactionLogHttpClientDaysTests
{
    private static readonly DateTime _start = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SendsTheRangeAndTheFeedsFilters_WithoutPagingParameters_AndReadsTheDays()
    {
        List<DateOnly> days = [new(2026, 9, 6), new(2026, 10, 1)];
        using var handler = new StubHandler(request =>
        {
            Assert.Equal("/api/TransactionLog/Days/7", request.RequestUri!.AbsolutePath);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal(_start.ToString("O", CultureInfo.InvariantCulture), query["start"].ToString());
            Assert.Equal(_start.AddDays(90).ToString("O", CultureInfo.InvariantCulture), query["end"].ToString());
            Assert.Equal(["Cash"], query["kinds"].ToArray());
            Assert.Equal(["USD"], query["currencies"].ToArray());
            Assert.Equal("Café & co", query["search"].ToString());
            Assert.Equal("Out", query["direction"].ToString());
            Assert.Equal(["Rent"], query["labels"].ToArray());
            Assert.False(query.ContainsKey("pageSize"));
            Assert.False(query.ContainsKey("cursorDate"));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(days) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };

        var result = await new TransactionLogHttpClient(http).GetDays(7, new(_start, _start.AddDays(90), 2,
            new TransactionLogCursor(_start, TransactionKind.Cash, 5), [TransactionKind.Cash], ["USD"], "Café & co", TransactionFlow.Out, ["Rent"]),
            TestContext.Current.CancellationToken);

        Assert.Equal(days, result);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
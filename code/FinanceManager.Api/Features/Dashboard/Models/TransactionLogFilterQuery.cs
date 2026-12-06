using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FinanceManager.Api.Features.Dashboard.Models;

/// <summary>Query-string filters shared by <c>ItemsPage</c> and <c>RangeChange</c> so every new filter is bound once.</summary>
// Parameterless record so ASP.NET Core MVC binds optional query properties and honours [BindRequired].
public sealed record TransactionLogFilterQuery
{
    [FromQuery(Name = "start"), BindRequired] public DateTime Start { get; init; }
    [FromQuery(Name = "end"), BindRequired] public DateTime End { get; init; }
    [FromQuery(Name = "kinds")] public TransactionKind[]? Kinds { get; init; }
    [FromQuery(Name = "currencies")] public string[]? Currencies { get; init; }
    [FromQuery(Name = "search")] public string? Search { get; init; }
    [FromQuery(Name = "direction")] public TransactionFlow? Direction { get; init; }
    [FromQuery(Name = "labels")] public string[]? Labels { get; init; }
}
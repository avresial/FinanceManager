using FinanceManager.Domain.Assets.Dtos;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>Either the status of the started run, or the reason why it was not started.</summary>
/// <param name="IsBusy">Another run is active; false means that the request itself cannot be carried out.</param>
public sealed record MissingPriceFetchStart(MissingPriceFetchStatus? Status, string? Refusal = null, bool IsBusy = false);
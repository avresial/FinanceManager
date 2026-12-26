using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>Why a manual price was not saved. Sent by name, so clients can rely on it instead of the message.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ManualPriceRefusal>))]
public enum ManualPriceRefusal
{
    InvalidPrice,
    InvalidDay,
    UnknownListing,
    ListingWithoutCurrency,
    WrongCurrency,
    Duplicate
}
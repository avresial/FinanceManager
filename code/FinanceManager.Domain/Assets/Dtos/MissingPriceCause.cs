using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Assets.Dtos;

[JsonConverter(typeof(JsonStringEnumConverter<MissingPriceCause>))]
public enum MissingPriceCause
{
    SourceGaveNoPrice,
    ExchangeWithoutPrices,
    Unknown
}
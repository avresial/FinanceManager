using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Assets.Dtos;

[JsonConverter(typeof(JsonStringEnumConverter<MissingPriceFetchState>))]
public enum MissingPriceFetchState
{
    Running,

    /// <summary>Paused by the limit of the source or by the regular price update. The run goes on by itself.</summary>
    Waiting,
    Stopping,

    /// <summary>Every day was handled.</summary>
    Completed,

    /// <summary>Stopped by an administrator or by a shutdown of the server.</summary>
    Stopped,

    /// <summary>Ended before the last day, because the source cannot be asked any more for now.</summary>
    EndedEarly
}
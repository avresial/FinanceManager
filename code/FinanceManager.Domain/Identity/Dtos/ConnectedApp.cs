namespace FinanceManager.Domain.Identity.Dtos;

public sealed record ConnectedApp(string Id, string Name, string? CallbackHost, DateTimeOffset? ConnectedOn, DateTimeOffset? LastUsed);
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using System.Globalization;
using System.Text;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FinanceManager.Infrastructure.Features.Mcp.OAuth;

public sealed class McpConnections(AppDbContext context, IOpenIddictAuthorizationManager authorizations)
{
    internal static string HostProperty => "callback_host";

    public static string CallbackHost(Uri uri) => uri.IsDefaultPort ? uri.IdnHost : $"{uri.IdnHost}:{uri.Port}";

    public static string DisplayName(string? appName)
    {
        var runes = (appName ?? string.Empty).Trim().EnumerateRunes()
            .Where(rune => Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format))
            .Take(81).ToArray();
        return runes.Length == 0 ? "Unnamed app"
            : string.Concat(runes.Take(80).Select(rune => rune.ToString())) + (runes.Length > 80 ? "…" : "");
    }

    public async Task<List<ConnectedApp>> ListAsync(int ownerId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var rows = await Owned(ownerId).AsNoTracking()
            .Where(a => a.Tokens.Any(t => t.Status == Statuses.Valid && (t.ExpirationDate == null || t.ExpirationDate > now)))
            .OrderByDescending(a => a.CreationDate)
            .Select(a => new
            {
                Grant = a,
                a.Application!.DisplayName,
                LastRefresh = a.Tokens.Where(t => t.Type == TokenTypeIdentifiers.RefreshToken).Max(t => t.RedemptionDate)
            }).ToListAsync(ct);

        List<ConnectedApp> apps = [];
        foreach (var row in rows)
        {
            var properties = await authorizations.GetPropertiesAsync(row.Grant, ct);
            apps.Add(new(row.Grant.Id!, DisplayName(row.DisplayName),
                properties.TryGetValue(HostProperty, out var host) ? host.GetString() : null,
                await authorizations.GetCreationDateAsync(row.Grant, ct),
                row.LastRefresh is DateTime date ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : null));
        }
        return apps;
    }

    public async Task<bool> DisconnectAsync(int ownerId, string id, CancellationToken ct)
    {
        var grant = await Owned(ownerId).SingleOrDefaultAsync(a => a.Id == id, ct);
        if (grant is null) return false;

        // Both token exchange and MCP validation check this grant, even for tokens minted by a racing refresh.
        if (!await authorizations.TryRevokeAsync(grant, ct))
            throw new InvalidOperationException("The connection could not be revoked.");
        return true;
    }

    private IQueryable<OpenIddictEntityFrameworkCoreAuthorization> Owned(int ownerId)
    {
        var subject = ownerId.ToString(CultureInfo.InvariantCulture);
        return context.Set<OpenIddictEntityFrameworkCoreAuthorization>()
            .Where(a => a.Subject == subject && a.Status == Statuses.Valid);
    }
}
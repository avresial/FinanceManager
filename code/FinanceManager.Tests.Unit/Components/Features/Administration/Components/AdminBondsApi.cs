using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using System.Net;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

/// <summary>Keeps bonds and answers like the API, unless it is told to refuse, or to lose requests or answers.</summary>
internal sealed class AdminBondsApi : HttpMessageHandler
{
    private int _nextRateId = 100;

    public List<BondDetails> Bonds { get; } = [];
    /// <summary>The changes that were asked for, with their content.</summary>
    public List<string> Changes { get; } = [];
    public (HttpStatusCode Status, string Reason)? Refusal { get; set; }
    /// <summary>Changes do not arrive.</summary>
    public bool LosesRequests { get; set; }
    /// <summary>Changes are made, but nobody hears of it.</summary>
    public bool LosesAnswers { get; set; }
    public bool FailsReads { get; set; }
    /// <summary>What happens right after a bond is read again.</summary>
    public Action? AfterNextRead { get; set; }
    /// <summary>What happens right before a bond is read again.</summary>
    public Action? BeforeNextRead { get; set; }
    public TaskCompletionSource? Held { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get)
        {
            if (FailsReads) throw new HttpRequestException("Unreachable.");
            if (path.EndsWith("/Currency/GetAll", StringComparison.Ordinal)) return Json(new List<Currency> { DefaultCurrency.PLN, new() { Id = 2, ShortName = "EUR", Symbol = "€" } });
            if (path.EndsWith("/BondDetails", StringComparison.Ordinal)) return Json(Bonds);
            if (BeforeNextRead is Action change)
            {
                BeforeNextRead = null;
                change();
            }

            if (AfterNextRead is Action arrive)
            {
                AfterNextRead = null;
                var early = Json(Bonds.Find(bond => bond.Id == IdIn(path, 3))!);
                arrive();
                return early;
            }

            return Bonds.Find(bond => bond.Id == IdIn(path, 3)) is BondDetails found ? Json(found) : new(HttpStatusCode.NotFound);
        }

        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Changes.Add($"{request.Method} {path}");
        if (Held is not null) await Held.Task;
        if (LosesRequests) throw new HttpRequestException("The request was lost.");
        if (Refusal is (HttpStatusCode status, string reason)) return new(status) { Content = new StringContent(reason) };
        var answer = Change(request.Method, path, request.RequestUri.Query, body);
        return LosesAnswers ? throw new HttpRequestException("The answer was lost.") : answer;
    }

    private HttpResponseMessage Change(HttpMethod method, string path, string query, string body)
    {
        if (path.EndsWith("/BondDetails", StringComparison.Ordinal))
        {
            if (method == HttpMethod.Post)
            {
                var created = Read<BondDetails>(body);
                created.Id = Bonds.Max(x => x.Id) + 1;
                created.CalculationMethods = [.. created.CalculationMethods.Select(rate => rate with { Id = _nextRateId++ })];
                Bonds.Add(created);
                return Json(created);
            }

            var update = Read<UpdateBondDetails>(body);
            var changed = Bonds.Find(x => x.Id == update.Id)!;
            if (IsStale(changed, query)) return Stale();
            (changed.Name, changed.Issuer, changed.UnitValue) = (update.NameToUpdate, update.IssuerToUpdate, update.UnitValueToUpdate);
            return Json(changed);
        }

        if (Bonds.Find(x => x.Id == IdIn(path, 3)) is not BondDetails bond) return new(HttpStatusCode.NotFound);
        if (IsStale(bond, query)) return Stale();
        if (!path.Contains("calculation-methods", StringComparison.Ordinal))
        {
            Bonds.Remove(bond);
            return new(HttpStatusCode.NoContent);
        }

        if (method == HttpMethod.Post) bond.CalculationMethods.Add(Read<BondCalculationMethod>(body) with { Id = _nextRateId++ });
        else if (method == HttpMethod.Delete) bond.CalculationMethods.RemoveAll(rate => rate.Id == IdIn(path, 5));
        else bond.CalculationMethods[bond.CalculationMethods.FindIndex(rate => rate.Id == IdIn(path, 5))] = Read<BondCalculationMethod>(body) with { Id = IdIn(path, 5) };
        return Json(bond);
    }

    private static bool IsStale(BondDetails bond, string query) => query != $"?version={bond.Version}";
    private static HttpResponseMessage Stale() => new(HttpStatusCode.Conflict) { Content = new StringContent("This bond was changed in the meantime. Check it and try again.") };
    private static int IdIn(string path, int place) => int.Parse(path.Split('/')[place]);
    private static T Read<T>(string body) => JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)!;
    // Written at once, so a later change does not reach an earlier answer.
    private static HttpResponseMessage Json<T>(T value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), System.Text.Encoding.UTF8, "application/json") };
}
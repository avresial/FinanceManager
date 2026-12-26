using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace FinanceManager.Api.Features.Identity.Services;

public sealed class PasswordResetEmailWorker(
    IServiceScopeFactory scopes,
    IOptions<PasswordResetOptions> options,
    IDateTimeProvider clock,
    ILogger<PasswordResetEmailWorker> logger) : BackgroundService
{
    private const int _addressCapacity = 10_000;

    // Failed deliveries are free up to this many per window. Without a limit, one address that always fails slowly could
    // keep the single worker busy for everybody.
    private const int _freeFailures = 10;
    private readonly Channel<string> _requests = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        AllowSynchronousContinuations = false,
    });
    private readonly Dictionary<string, AddressHistory> _addresses = new(StringComparer.Ordinal);

    // A flood leaves one warning a minute instead of one per dropped request.
    private long _lastDropWarning;

    /// <summary>Never waits or reports back: the caller answers the same whether or not the request was taken.</summary>
    public void Enqueue(string address)
    {
        if (_requests.Writer.TryWrite(address)) return;

        var now = clock.UtcNow.Ticks;
        var last = Interlocked.Read(ref _lastDropWarning);
        if (now - last >= TimeSpan.TicksPerMinute && Interlocked.CompareExchange(ref _lastDropWarning, now, last) == last)
            logger.LogWarning("The password reset queue is full; new requests are dropped until it has room.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var address in _requests.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                var settings = options.Value;
                var login = address.Trim().ToLowerInvariant();
                if (!AllowAddress(login, clock.UtcNow, settings))
                    continue;

                await using var scope = scopes.CreateAsyncScope();
                var reset = scope.ServiceProvider.GetRequiredService<IPasswordResetService>();
                var token = await reset.RequestReset(login, stoppingToken);
                if (token is null)
                    continue;

                var baseUri = new Uri(settings.PublicBaseUrl!.TrimEnd('/') + "/");
                var link = new Uri(baseUri, $"reset-password#token={token}");
                var sender = scope.ServiceProvider.GetRequiredService<IPasswordResetEmailSender>();
                try
                {
                    await sender.Send(login, link, settings.TokenValidityMinutes, stoppingToken);
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                {
                    // A mail that never left must not use up the limits of the person asking for it.
                    if (TryReturnAttempt(login, clock.UtcNow, settings))
                        await reset.DiscardReset(token, stoppingToken);

                    throw;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Transport errors can echo the SMTP envelope and message contents, so only their type is logged.
                logger.LogWarning("A password reset email could not be processed ({ErrorType}).", exception.GetType().Name);
            }
        }
    }

    private bool AllowAddress(string login, DateTime now, PasswordResetOptions settings)
    {
        var key = KeyOf(login);
        if (!_addresses.TryGetValue(key, out var history))
        {
            // Forget the address that has been quiet the longest instead of refusing new ones, so asking for many
            // addresses cannot lock everybody else out. The account limit in the database still holds.
            if (_addresses.Count == _addressCapacity)
                _addresses.Remove(_addresses.MinBy(x => x.Value.LastRequest).Key);

            history = new AddressHistory();
            _addresses.Add(key, history);
        }

        history.LastRequest = now;
        if (CountRecent(history.Attempts, now, settings) >= settings.AddressRequestLimit)
            return false;

        history.Attempts.Add(now);
        return true;
    }

    private bool TryReturnAttempt(string login, DateTime now, PasswordResetOptions settings)
    {
        if (!_addresses.TryGetValue(KeyOf(login), out var history) ||
            CountRecent(history.Failures, now, settings) >= _freeFailures)
            return false;

        history.Failures.Add(now);
        // The failed attempt is the newest one: requests are handled one at a time.
        if (history.Attempts.Count > 0)
            history.Attempts.RemoveAt(history.Attempts.Count - 1);

        return true;
    }

    private static int CountRecent(List<DateTime> times, DateTime now, PasswordResetOptions settings)
    {
        var cutoff = now.AddMinutes(-settings.RequestWindowMinutes);
        times.RemoveAll(time => time <= cutoff);
        return times.Count;
    }

    private static string KeyOf(string login) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(login)));

    private sealed class AddressHistory
    {
        public List<DateTime> Attempts { get; } = [];
        public List<DateTime> Failures { get; } = [];
        public DateTime LastRequest { get; set; }
    }
}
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
    private readonly Channel<string> _requests = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        AllowSynchronousContinuations = false,
    });
    private readonly Dictionary<string, Queue<DateTime>> _attempts = new(StringComparer.Ordinal);

    // Set while requests are being dropped, so a flood leaves one warning instead of one per request.
    private int _isDropping;

    /// <summary>Never waits or reports back: the caller answers the same whether or not the request was taken.</summary>
    public void Enqueue(string address)
    {
        if (_requests.Writer.TryWrite(address))
            Interlocked.Exchange(ref _isDropping, 0);
        else if (Interlocked.Exchange(ref _isDropping, 1) == 0)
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
                    ReturnAttempt(login);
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
        var cutoff = now.AddMinutes(-settings.RequestWindowMinutes);
        var key = KeyOf(login);
        if (!_attempts.TryGetValue(key, out var attempts))
        {
            // Forget the address that has been quiet the longest instead of refusing new ones, so asking for many
            // addresses cannot lock everybody else out. The account limit in the database still holds.
            if (_attempts.Count == _addressCapacity)
                _attempts.Remove(_attempts.MinBy(x => x.Value.LastOrDefault()).Key);

            attempts = new Queue<DateTime>();
            _attempts.Add(key, attempts);
        }

        while (attempts.TryPeek(out var oldest) && oldest <= cutoff)
            attempts.Dequeue();

        if (attempts.Count >= settings.AddressRequestLimit)
            return false;

        attempts.Enqueue(now);
        return true;
    }

    private void ReturnAttempt(string login)
    {
        if (_attempts.TryGetValue(KeyOf(login), out var attempts))
            attempts.TryDequeue(out _);
    }

    private static string KeyOf(string login) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(login)));
}
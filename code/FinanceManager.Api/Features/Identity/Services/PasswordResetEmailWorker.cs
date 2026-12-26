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

    public void Enqueue(string address) => _requests.Writer.TryWrite(address);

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
                await sender.Send(login, link, settings.TokenValidityMinutes, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Transport errors can echo the SMTP envelope and message contents.
                logger.LogWarning("A password reset email could not be processed.");
            }
        }
    }

    private bool AllowAddress(string login, DateTime now, PasswordResetOptions settings)
    {
        var cutoff = now.AddMinutes(-settings.RequestWindowMinutes);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(login)));
        if (!_attempts.TryGetValue(key, out var attempts))
        {
            if (_attempts.Count == _addressCapacity)
            {
                foreach (var expired in _attempts.Where(x => x.Value.Last() <= cutoff).Select(x => x.Key).ToArray())
                    _attempts.Remove(expired);

                if (_attempts.Count == _addressCapacity)
                    return false;
            }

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
}
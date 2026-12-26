using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Identity;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity;

/// <summary>
/// Hosts the password-reset API in Development on the EF in-memory test database, with a controllable clock, a fake
/// mail sender and captured logs. Every test builds its own host, so seeded users, tokens and sent mail never leak
/// between tests. Helpers seed and inspect state through services; HTTP is used for everything under test.
/// </summary>
public sealed class PasswordResetHarness : IDisposable
{
    public const string SenderAddress = "sender@example.test";
    public const string PublicBaseUrl = "https://app.example.test/";
    public const string OriginalPassword = "original-password";
    public static readonly DateTime StartUtc = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    private readonly FinanceManagerApiTestApp _app;
    private int _barrierCount;

    public PasswordResetHarness(
        Action<PasswordResetOptions>? configureOptions = null,
        Action<IServiceCollection>? configureServices = null)
    {
        _app = new FinanceManagerApiTestApp(services =>
        {
            services.RemoveAll<IDateTimeProvider>();
            services.AddSingleton<IDateTimeProvider>(Clock);
            services.RemoveAll<IPasswordResetEmailSender>();
            services.AddSingleton<IPasswordResetEmailSender>(Sender);
            services.AddSingleton<ILoggerProvider>(Logs);

            // Complete, valid configuration by default; tests break it on purpose through configureOptions.
            services.Configure<PasswordResetOptions>(options =>
            {
                options.SmtpHost = "mail.example.test";
                options.SmtpPort = 587;
                options.SmtpSecurity = "StartTls";
                options.SenderAddress = SenderAddress;
                options.PublicBaseUrl = PublicBaseUrl;
                options.TokenValidityMinutes = 30;
                options.AddressRequestLimit = 5;
                options.AccountRequestLimit = 3;
                options.RequestWindowMinutes = 60;
                configureOptions?.Invoke(options);
            });

            configureServices?.Invoke(services);
        }, Environments.Development);
    }

    public FakeClock Clock { get; } = new(StartUtc);
    public FakePasswordResetEmailSender Sender { get; } = new();
    public LogCapture Logs { get; } = new();

    public HttpClient Client => _app.Client;
    public IServiceProvider Services => _app.Services;

    public Task<HttpResponseMessage> ForgotAsync(string login) =>
        Client.PostAsJsonAsync("api/PasswordReset/forgot-password", new ForgotPasswordRequest(login), TestContext.Current.CancellationToken);

    public Task<HttpResponseMessage> ResetAsync(string token, string newPassword) =>
        Client.PostAsJsonAsync("api/PasswordReset/reset-password", new ResetPasswordRequest(token, newPassword), TestContext.Current.CancellationToken);

    public Task<bool> IsAvailableAsync() =>
        Client.GetFromJsonAsync<bool>("api/PasswordReset/availability", TestContext.Current.CancellationToken);

    public async Task DrainAsync()
    {
        var index = ++_barrierCount;
        var marker = $"worker-barrier-{index}@example.test";
        await SeedUserAsync(marker, 19000 + index);
        var reached = Sender.Mark(marker);
        (await ForgotAsync(marker)).EnsureSuccessStatusCode();
        await reached.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    public async Task SeedUserAsync(string login, int userId, string password = OriginalPassword, bool legacyHash = false)
    {
        using var scope = _app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.Users.Add(new UserDto
        {
            Id = userId,
            Login = login,
            Password = legacyHash ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(password))) : PasswordHash.Create(password),
            CreationDate = StartUtc.AddDays(-30),
        });
        await database.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public async Task<string> StoredPasswordAsync(int userId)
    {
        using var scope = _app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await database.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.Password)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    public async Task<List<PasswordResetToken>> ResetTokensAsync(int userId)
    {
        using var scope = _app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await database.PasswordResetTokens.AsNoTracking()
            .Where(token => token.UserId == userId)
            .OrderBy(token => token.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    public async Task<string> IssueRefreshTokenAsync(int userId)
    {
        using var scope = _app.Services.CreateScope();
        var refreshTokens = scope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
        return await refreshTokens.Issue(userId, TestContext.Current.CancellationToken);
    }

    public async Task<RefreshTokenRotationResult> RotateRefreshTokenAsync(string rawToken)
    {
        using var scope = _app.Services.CreateScope();
        var refreshTokens = scope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
        return await refreshTokens.ValidateAndRotate(rawToken, TestContext.Current.CancellationToken);
    }

    /// <summary>Extracts the raw token from a reset link of the form <c>/reset-password#token=...</c>.</summary>
    public static string TokenFrom(Uri link)
    {
        const string prefix = "#token=";
        Assert.StartsWith(prefix, link.Fragment, StringComparison.Ordinal);
        return link.Fragment[prefix.Length..];
    }

    /// <summary>The stored form of a raw token; the database must hold this, never the raw value.</summary>
    public static string HashOf(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    public void Dispose() => _app.Dispose();

    public sealed record SentMail(string Address, Uri Link, int ValidityMinutes);

    /// <summary>Clock whose time only moves when a test advances it, so expiry and limit windows are deterministic.</summary>
    public sealed class FakeClock : IDateTimeProvider
    {
        public FakeClock(DateTime utcNow) => UtcNow = utcNow;

        public DateTime UtcNow { get; private set; }

        public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
    }

    /// <summary>
    /// Records every send before doing anything else, so tests can read the link even when the send fails or is held.
    /// <see cref="BlockNextSend"/> holds exactly one send after it has been recorded, until <see cref="ReleaseBlockedSend"/>.
    /// </summary>
    public sealed class FakePasswordResetEmailSender : IPasswordResetEmailSender
    {
        private readonly ConcurrentQueue<SentMail> _sent = new();
        private TaskCompletionSource? _gate;
        private TaskCompletionSource? _started;
        private TaskCompletionSource? _marker;
        private string? _markerAddress;

        public IReadOnlyList<SentMail> Sent => [.. _sent];

        /// <summary>When set, every send fails with this exception after being recorded.</summary>
        public Exception? FailWith { get; set; }

        /// <summary>Holds the next send. The returned task completes once that send has been recorded and is waiting.</summary>
        public Task BlockNextSend()
        {
            _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _started.Task;
        }

        public void ReleaseBlockedSend() => _gate?.TrySetResult();

        public Task Mark(string address)
        {
            _markerAddress = address;
            _marker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _marker.Task;
        }


        public async Task Send(string address, Uri link, int validityMinutes, CancellationToken cancellationToken)
        {
            if (address == _markerAddress)
            {
                _marker?.TrySetResult();
                return;
            }

            _sent.Enqueue(new SentMail(address, link, validityMinutes));

            // Interlocked exchange makes the block apply to one send only.
            Interlocked.Exchange(ref _started, null)?.TrySetResult();
            if (_gate is { } gate)
                await gate.Task.WaitAsync(cancellationToken);

            if (FailWith is { } failure) throw failure;
        }
    }

    /// <summary>Captures formatted log messages, including exception text, so tests can prove what was not logged.</summary>
    public sealed class LogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyList<string> Messages => [.. _messages];

        public ILogger CreateLogger(string categoryName) => new CaptureLogger(_messages);

        public void Dispose()
        {
        }

        private sealed class CaptureLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var text = formatter(state, exception);
                messages.Enqueue(exception is null ? text : $"{text} {exception}");
            }
        }
    }
}
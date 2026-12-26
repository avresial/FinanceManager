using FinanceManager.Application.Shared.Options;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using System.Text.Encodings.Web;

namespace FinanceManager.Api.Features.Identity.Services;

internal sealed class SmtpPasswordResetEmailSender(IOptions<PasswordResetOptions> options) : IPasswordResetEmailSender
{
    public async Task Send(string address, Uri link, int validityMinutes, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(settings.SenderAddress!));
        message.To.Add(new MailboxAddress(string.Empty, address));
        message.Subject = "Reset your FinanceManager password";
        var safeLink = HtmlEncoder.Default.Encode(link.AbsoluteUri);
        message.Body = new BodyBuilder
        {
            TextBody = $"Reset your FinanceManager password: {link.AbsoluteUri}\n\n"
                + $"This link expires in {validityMinutes} minutes. If you did not request it, you can ignore this email.",
            HtmlBody = $"<p><a href=\"{safeLink}\">Reset your FinanceManager password</a></p>"
                + $"<p>This link expires in {validityMinutes} minutes. If you did not request it, you can ignore this email.</p>",
        }.ToMessageBody();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var smtp = new SmtpClient();
        var security = settings.SmtpSecurity switch
        {
            "ImplicitTls" => SecureSocketOptions.SslOnConnect,
            "None" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls,
        };
        await smtp.ConnectAsync(settings.SmtpHost!, settings.SmtpPort, security, timeout.Token);
        if (!string.IsNullOrWhiteSpace(settings.SmtpUsername))
            await smtp.AuthenticateAsync(settings.SmtpUsername, settings.SmtpPassword!, timeout.Token);
        await smtp.SendAsync(message, timeout.Token);

        try
        {
            await smtp.DisconnectAsync(true, timeout.Token);
        }
        catch (Exception)
        {
            // The server has accepted the mail, so a failed goodbye must not count as a failed delivery.
        }
    }
}
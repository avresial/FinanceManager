namespace FinanceManager.Api.Features.Identity.Services;

public interface IPasswordResetEmailSender
{
    Task Send(string address, Uri link, int validityMinutes, CancellationToken cancellationToken);
}
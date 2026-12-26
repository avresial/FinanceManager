using System.Net.Mail;

namespace FinanceManager.Application.Shared.Options;

public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";

    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 587;
    public string SmtpSecurity { get; set; } = "StartTls";
    public string? SmtpUsername { get; set; }
    public string? SmtpPassword { get; set; }
    public string? SenderAddress { get; set; }
    public string? PublicBaseUrl { get; set; }
    public int TokenValidityMinutes { get; set; } = 30;
    public int AddressRequestLimit { get; set; } = 5;
    public int AccountRequestLimit { get; set; } = 3;
    public int RequestWindowMinutes { get; set; } = 60;

    public bool IsAvailable(bool development) =>
        !string.IsNullOrWhiteSpace(SmtpHost) &&
        SmtpPort is > 0 and <= 65535 &&
        TokenValidityMinutes is > 0 and <= 60 &&
        AddressRequestLimit > 0 && AccountRequestLimit > 0 &&
        RequestWindowMinutes is > 0 and <= 1440 &&
        MailAddress.TryCreate(SenderAddress, out var sender) && sender.Address == SenderAddress &&
        Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var uri) &&
        (uri.Scheme == "https" || (development && uri.Scheme == "http" && uri.IsLoopback)) &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        string.IsNullOrWhiteSpace(SmtpUsername) == string.IsNullOrWhiteSpace(SmtpPassword) &&
        (SmtpSecurity is "StartTls" or "ImplicitTls" ||
         (SmtpSecurity == "None" && development && IsLoopback(SmtpHost) && string.IsNullOrWhiteSpace(SmtpUsername)));

    private static bool IsLoopback(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        (System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address));
}
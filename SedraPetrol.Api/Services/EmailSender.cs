using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace SedraPetrol.Api.Services;

/// <summary>
/// Outgoing mail server ("Email" section), used by the mobile app for sign-in codes.
/// Set the password with the environment variable Email__Password, not in the file.
/// Port 587 (STARTTLS) is supported; port 465 (TLS from the start) is not supported by .NET's SmtpClient.
/// </summary>
public class EmailOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = string.Empty;
    public string FromName { get; set; } = "Bin Sidra Gas";
    /// <summary>Only for a local test mail server. Codes must never travel unencrypted in production.</summary>
    public bool AllowUnencrypted { get; set; }
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}

public class SmtpEmailSender : IEmailSender
{
    private readonly EmailOptions _opt;
    public SmtpEmailSender(IOptions<EmailOptions> opt) => _opt = opt.Value;

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_opt.Host) || string.IsNullOrWhiteSpace(_opt.From))
            throw new InvalidOperationException("Email:Host and Email:From are not set, so the email was not sent.");
        if (_opt.Port == 465)
            throw new InvalidOperationException("Email:Port 465 is not supported; use 587 (STARTTLS).");
        using var message = new MailMessage(new MailAddress(_opt.From, _opt.FromName), new MailAddress(to))
        {
            Subject = subject, Body = body, IsBodyHtml = false,
            BodyEncoding = System.Text.Encoding.UTF8, SubjectEncoding = System.Text.Encoding.UTF8,
        };
        using var client = new SmtpClient(_opt.Host, _opt.Port) { EnableSsl = !_opt.AllowUnencrypted, Timeout = 20_000 };
        if (!string.IsNullOrEmpty(_opt.User)) client.Credentials = new NetworkCredential(_opt.User, _opt.Password ?? string.Empty);
        await client.SendMailAsync(message, ct);
    }
}

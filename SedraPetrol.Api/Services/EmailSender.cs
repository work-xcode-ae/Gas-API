using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace SedraPetrol.Api.Services;

/// <summary>Outgoing mail server ("Email" section). Set the password with the environment variable Email__Password, not in the file.</summary>
public class EmailOptions
{
    public string Host { get; set; } = string.Empty;
    /// <summary>587 = STARTTLS, 465 = TLS from the start.</summary>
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
        var message = new MimeMessage { Subject = subject, Body = new TextPart("plain") { Text = body } };
        message.From.Add(new MailboxAddress(_opt.FromName, _opt.From));
        message.To.Add(MailboxAddress.Parse(to));

        using var client = new SmtpClient { Timeout = 20_000 };
        var security = _opt.AllowUnencrypted ? SecureSocketOptions.Auto
                     : _opt.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await client.ConnectAsync(_opt.Host, _opt.Port, security, ct);
        if (!string.IsNullOrEmpty(_opt.User)) await client.AuthenticateAsync(_opt.User, _opt.Password ?? string.Empty, ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}

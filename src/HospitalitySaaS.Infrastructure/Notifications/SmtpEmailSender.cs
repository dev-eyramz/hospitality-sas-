using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Real email delivery via plain SMTP (System.Net.Mail — part of the
/// base class library, no extra package). NOTE ON THIS CHOICE:
/// Microsoft's own docs mark SmtpClient as "not recommended" for new
/// development and point to MailKit instead (better auth/TLS
/// negotiation, still maintained). This codebase doesn't take that
/// route ONLY because adding a new third-party package here can't be
/// verified in this environment (no network access to confirm it
/// resolves/restores) — TwilioSmsSender and Stripe.net were already
/// package references before this round, so their resolution was a
/// given, not a new risk being introduced. SmtpClient still works
/// fine against any standard SMTP relay (SES, SendGrid, Postmark all
/// expose one) with STARTTLS, which is what this defaults to. Swap
/// this for a MailKit-based implementation when someone can actually
/// run `dotnet restore` against it.
///
/// Same three-setting config shape as Twilio's (Smtp:Host / Smtp:Port
/// / Smtp:Username / Smtp:Password / Smtp:FromAddress in
/// appsettings.json), same "registered only if configured, otherwise
/// UnconfiguredEmailSender" wiring in Program.cs.
/// </summary>
public class SmtpEmailSender : IEmailSender
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _username;
    private readonly string _password;
    private readonly string _fromAddress;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(IConfiguration config, ILogger<SmtpEmailSender> logger)
    {
        _host = config["Smtp:Host"] ?? throw new InvalidOperationException("Smtp:Host is not configured.");
        _port = int.TryParse(config["Smtp:Port"], out var p) ? p : 587;
        _username = config["Smtp:Username"] ?? "";
        _password = config["Smtp:Password"] ?? "";
        _fromAddress = config["Smtp:FromAddress"]
            ?? throw new InvalidOperationException("Smtp:FromAddress is not configured.");
        _logger = logger;
    }

    public async Task<EmailSendResult> SendAsync(string toEmail, string subject, string body, CancellationToken ct)
    {
        try
        {
            using var client = new SmtpClient(_host, _port)
            {
                EnableSsl = true,
                Credentials = new NetworkCredential(_username, _password)
            };

            using var message = new MailMessage(_fromAddress, toEmail, subject, body);
            await client.SendMailAsync(message, ct);
            return new EmailSendResult(true, null);
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException)
        {
            // Caller (AuthService.ForgotPasswordAsync) treats a send
            // failure as "log it, still return success to the client"
            // — see that method's doc comment on why a failed send
            // must never surface as a distinguishable error response.
            _logger.LogError(ex, "Failed to send email to {Email}", toEmail);
            return new EmailSendResult(false, ex.Message);
        }
    }
}

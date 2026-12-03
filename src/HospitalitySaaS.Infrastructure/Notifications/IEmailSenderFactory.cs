using System.Text.Json;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Resolves the correct IEmailSender for the current tenant based on
/// their active integration config in tenant_integration_configs.
/// Falls back to the platform-wide default (SmtpEmailSender or
/// UnconfiguredEmailSender from Program.cs) when the tenant has no active
/// email integration configured — same conditional registration shape
/// as the platform-wide sender.
///
/// This replaces the singleton IEmailSender registration in Program.cs
/// for any request-scoped consumer that needs per-tenant email routing.
/// The singleton registrations remain as the "platform default" that
/// the factory falls back to.
/// </summary>
public interface IEmailSenderFactory
{
    Task<IEmailSender> GetSenderAsync(CancellationToken ct);
}

public class EmailSenderFactory : IEmailSenderFactory
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IServiceProvider _serviceProvider;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;

    public EmailSenderFactory(
        AppDbContext db,
        ITenantContext tenantContext,
        IServiceProvider serviceProvider,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory)
    {
        _db = db;
        _tenantContext = tenantContext;
        _serviceProvider = serviceProvider;
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
    }

    public async Task<IEmailSender> GetSenderAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return _serviceProvider.GetRequiredService<DefaultEmailSenderHolder>().Sender;

        var config = await _db.TenantIntegrationConfigs.AsNoTracking()
            .Where(c => c.TenantId == _tenantContext.TenantId
                && c.IntegrationType == "Email"
                && c.IsActive)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);

        if (config is null)
            return _serviceProvider.GetRequiredService<DefaultEmailSenderHolder>().Sender;

        return BuildSender(config, _httpClientFactory, _loggerFactory);
    }

    internal static IEmailSender BuildSender(
        Domain.Entities.TenantIntegrationConfig config,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory)
    {
        var json = JsonDocument.Parse(config.ConfigJson);
        var root = json.RootElement;

        return config.Provider.ToUpperInvariant() switch
        {
            "SMTP" => new ConfigurableSmtpEmailSender(
                host: root.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "",
                port: root.TryGetProperty("port", out var p) && int.TryParse(p.GetString(), out var port) ? port : 587,
                username: root.TryGetProperty("username", out var u) ? u.GetString() ?? "" : "",
                password: root.TryGetProperty("password", out var pw) ? pw.GetString() ?? "" : "",
                fromAddress: root.TryGetProperty("fromAddress", out var fa) ? fa.GetString() ?? "" : ""),
            "LETTR" => new LettrEmailSender(
                httpClientFactory.CreateClient("LettrEmail"),
                apiKey: root.TryGetProperty("apiKey", out var apiKey) ? apiKey.GetString() ?? "" : "",
                fromAddress: root.TryGetProperty("fromAddress", out var lettrFrom) ? lettrFrom.GetString() ?? "" : "",
                fromName: root.TryGetProperty("fromName", out var fromName) ? fromName.GetString() : null,
                loggerFactory.CreateLogger<LettrEmailSender>()),
            _ => new UnconfiguredEmailSender()
        };
    }
}

/// <summary>
/// Holds the platform-wide default IEmailSender (resolved once at
/// startup from Program.cs's conditional registration). The factory
/// falls back to this when a tenant has no active email config.
/// </summary>
public class DefaultEmailSenderHolder
{
    public IEmailSender Sender { get; }
    public DefaultEmailSenderHolder(IEmailSender sender) { Sender = sender; }
}

/// <summary>
/// SMTP sender built from per-tenant config_json rather than
/// appsettings.json. Same SmtpClient approach as SmtpEmailSender —
/// see that class's doc comment for the MailKit caveat.
/// </summary>
public class ConfigurableSmtpEmailSender : IEmailSender
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _username;
    private readonly string _password;
    private readonly string _fromAddress;

    public ConfigurableSmtpEmailSender(string host, int port, string username, string password, string fromAddress)
    {
        _host = host;
        _port = port;
        _username = username;
        _password = password;
        _fromAddress = fromAddress;
    }

    public async Task<EmailSendResult> SendAsync(string toEmail, string subject, string body, CancellationToken ct)
    {
        try
        {
            using var client = new System.Net.Mail.SmtpClient(_host, _port)
            {
                EnableSsl = true,
                Credentials = new System.Net.NetworkCredential(_username, _password)
            };
            using var message = new System.Net.Mail.MailMessage(_fromAddress, toEmail, subject, body);
            await client.SendMailAsync(message, ct);
            return new EmailSendResult(true, null);
        }
        catch (Exception ex)
        {
            return new EmailSendResult(false, ex.Message);
        }
    }
}

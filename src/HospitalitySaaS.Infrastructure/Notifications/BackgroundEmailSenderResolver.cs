using System.Text.Json;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Same job as EmailSenderFactory (resolve the tenant's configured
/// email provider from tenant_integration_configs), but for the
/// background/outbox call path — see IPushSenderFactory's doc comment
/// for why this can't just reuse EmailSenderFactory: that one is
/// built around the request-scoped ITenantContext + AppDbContext,
/// neither of which exists here. Used by UnifiedNotificationDispatcher
/// for the Email channel.
/// </summary>
public interface IBackgroundEmailSenderResolver
{
    Task<IEmailSender> GetSenderAsync(Guid tenantId, CancellationToken ct);
}

public class BackgroundEmailSenderResolver : IBackgroundEmailSenderResolver
{
    private readonly OutboxDbContext _db;
    private readonly DefaultEmailSenderHolder _defaultHolder;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;

    public BackgroundEmailSenderResolver(
        OutboxDbContext db,
        DefaultEmailSenderHolder defaultHolder,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory)
    {
        _db = db;
        _defaultHolder = defaultHolder;
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
    }

    public async Task<IEmailSender> GetSenderAsync(Guid tenantId, CancellationToken ct)
    {
        var config = await _db.Set<Domain.Entities.TenantIntegrationConfig>().AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.IntegrationType == "Email" && c.IsActive)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);

        if (config is null)
            return _defaultHolder.Sender;

        if (string.Equals(config.Provider, "Lettr", StringComparison.OrdinalIgnoreCase))
            return EmailSenderFactory.BuildSender(config, _httpClientFactory, _loggerFactory);

        if (!string.Equals(config.Provider, "SMTP", StringComparison.OrdinalIgnoreCase))
            return _defaultHolder.Sender; // unrecognized provider — fall back rather than fail the whole notification

        using var doc = JsonDocument.Parse(config.ConfigJson);
        var root = doc.RootElement;
        string Get(string key) => root.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";

        return new ConfigurableSmtpEmailSender(
            host: Get("host"),
            port: int.TryParse(Get("port"), out var port) ? port : 587,
            username: Get("username"),
            password: Get("password"),
            fromAddress: Get("fromAddress"));
    }
}

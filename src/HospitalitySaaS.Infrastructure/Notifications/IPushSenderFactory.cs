using System.Net.Http;
using System.Text.Json;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Resolves the right IPushSender per (tenant, platform) from
/// tenant_integration_configs (integration_type='Push', provider=
/// 'Fcm'|'Apns'), falling back to the platform-wide default from
/// appsettings.json's Push:Fcm / Push:Apns, then to UnconfiguredPushSender.
/// Same three-tier fallback shape as EmailSenderFactory/
/// SmsSenderFactory.
///
/// This factory is used by UnifiedNotificationDispatcher, which runs
/// OUTSIDE a request scope (see OutboxDispatcherService's doc
/// comment) — so unlike EmailSenderFactory/SmsSenderFactory (which
/// read ITenantContext + the request-scoped AppDbContext), this one
/// takes an explicit tenantId parameter and reads via the
/// cross-tenant OutboxDbContext, since that's the only DB access this
/// call path has.
/// </summary>
public interface IPushSenderFactory
{
    Task<IPushSender> GetSenderAsync(Guid tenantId, Domain.Entities.PushProvider provider, CancellationToken ct);
}

public class PushSenderFactory : IPushSenderFactory
{
    private readonly OutboxDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly DefaultPushSenderHolder _defaultHolder;

    public PushSenderFactory(OutboxDbContext db, IHttpClientFactory httpClientFactory, IConfiguration config,
        ILoggerFactory loggerFactory, DefaultPushSenderHolder defaultHolder)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _config = config;
        _loggerFactory = loggerFactory;
        _defaultHolder = defaultHolder;
    }

    public async Task<IPushSender> GetSenderAsync(Guid tenantId, Domain.Entities.PushProvider provider, CancellationToken ct)
    {
        var providerName = provider.ToString(); // "Fcm" or "Apns"

        var config = await _db.Set<Domain.Entities.TenantIntegrationConfig>().AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.IntegrationType == "Push" && c.Provider == providerName && c.IsActive)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);

        if (config is not null)
        {
            var built = BuildFromConfigJson(provider, config.ConfigJson);
            if (built is not null)
                return built;
        }

        // Fall back to the platform-wide default for this provider,
        // configured once in appsettings.json rather than per tenant.
        var platformDefault = provider == Domain.Entities.PushProvider.Fcm
            ? _defaultHolder.Fcm
            : _defaultHolder.Apns;

        return platformDefault ?? _defaultHolder.Logging;
    }

    private IPushSender? BuildFromConfigJson(Domain.Entities.PushProvider provider, string configJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(configJson);
            var root = doc.RootElement;
            string Get(string key) => root.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";

            var http = _httpClientFactory.CreateClient(provider == Domain.Entities.PushProvider.Fcm ? "fcm-push" : "apns-push");

            return provider switch
            {
                Domain.Entities.PushProvider.Fcm => new FcmPushSender(
                    http, Get("projectId"), Get("clientEmail"), Get("privateKeyPem"),
                    _loggerFactory.CreateLogger<FcmPushSender>()),
                Domain.Entities.PushProvider.Apns => new ApnsPushSender(
                    http, Get("teamId"), Get("keyId"), Get("bundleId"), Get("privateKeyPem"),
                    bool.TryParse(Get("useSandbox"), out var sb) && sb,
                    _loggerFactory.CreateLogger<ApnsPushSender>()),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null; // malformed config_json — caller falls through to the platform default
        }
    }
}

/// <summary>
/// Holds the platform-wide default push senders (built once from
/// appsettings.json's Push:Fcm / Push:Apns sections in Program.cs, or
/// null if that provider isn't configured platform-wide) plus the
/// always-available UnconfiguredPushSender fallback.
/// </summary>
public class DefaultPushSenderHolder
{
    public IPushSender? Fcm { get; }
    public IPushSender? Apns { get; }
    public IPushSender Logging { get; }

    public DefaultPushSenderHolder(IPushSender? fcm, IPushSender? apns, IPushSender logging)
    {
        Fcm = fcm;
        Apns = apns;
        Logging = logging;
    }
}

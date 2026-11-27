using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// Everything a pluggable (Eganow/Hubtel/Paystack) gateway needs to
/// make a call for one tenant — a thin projection of
/// TenantPaymentGatewayConfig, not the entity itself, so gateway
/// classes don't take an EF-tracked object or a dependency on
/// Domain/Persistence beyond this file.
/// </summary>
public record PluggableGatewayConfig(
    Guid TenantId,
    string? ApiUsername,
    string? ApiPassword,
    string? XAuth,
    string? WebhookUrl,
    string? ApiBaseUrl = null,
    string? PayoutApiUsername = null,
    string? PayoutApiPassword = null,
    string? PayoutXAuth = null
);

public record TenantPluggableGateway(Guid ConfigId, string Purpose, IPaymentGateway Gateway);

/// <summary>
/// Resolves tenant-specific pluggable providers (Eganow/Hubtel/Paystack).
/// Collection requests use the collection-purpose credentials; explicit
/// third-party disbursements resolve their purpose-specific config.
/// Tenant collections fail closed when no tenant-specific config is
/// active; platform subscription credentials are never a fallback.
///
/// Unlike StripePaymentGateway/TwilioSmsSender (registered once,
/// process-global config), pluggable gateways are instantiated fresh
/// per call with that tenant's own credentials — there's no single
/// "the" Eganow account for this process the way there's one Stripe
/// account, so nothing about these gateways can be a DI singleton.
/// </summary>
public interface IPaymentGatewayFactory
{
    Task<IPaymentGateway> GetGatewayAsync(Guid tenantId, CancellationToken ct);
    IPaymentGateway CreateGateway(PaymentGatewayProvider provider, PluggableGatewayConfig config);

    /// <summary>
    /// Used by the pluggable-provider webhook endpoints (which know
    /// the tenant and provider from the callback URL path, not from
    /// verified payload metadata the way Stripe's single-endpoint
    /// design allows — see EganowPaymentGateway's doc comment) to
    /// build the exact gateway instance that can verify a specific
    /// tenant+provider's inbound webhook.
    /// </summary>
    Task<IPaymentGateway?> GetPluggableGatewayAsync(Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct);
    Task<IReadOnlyList<TenantPluggableGateway>> GetPluggableGatewaysAsync(
        Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct);
}

public class PaymentGatewayFactory : IPaymentGatewayFactory
{
    private readonly AppDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;

    public PaymentGatewayFactory(
        AppDbContext db,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
    }

    public async Task<IPaymentGateway> GetGatewayAsync(Guid tenantId, CancellationToken ct)
    {
        // Not RLS-scoped (see 033_tenant_payment_gateway_configs.sql)
        // and TenantPaymentGatewayConfig doesn't implement
        // IMustHaveTenant, so this is a plain filtered read, not one
        // that depends on ITenantContext being set for the current
        // request — deliberately, since this runs both inside normal
        // tenant requests (InitiatePaymentAsync) and from webhook
        // requests that never had tenant context resolved.
        var config = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(c => c.TenantId == tenantId
                && c.ConfigurationPurpose == "collection" && c.IsActive)
            // Deterministic pick when a tenant has multiple active rows
            // for the same provider (multi-service Eganow credentials —
            // see migration's KNOWN REMAINING GAP note): the ''
            // (default/primary) service_label wins over a named one,
            // rather than depending on DB row order.
            .OrderBy(c => c.ServiceLabel == "" ? 0 : 1).ThenBy(c => c.ServiceLabel)
            .FirstOrDefaultAsync(ct);

        if (config is null)
            return new UnconfiguredPaymentGateway();

        return CreateGateway(config.Provider, ToPluggableConfig(config));
    }

    public async Task<IPaymentGateway?> GetPluggableGatewayAsync(Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct)
    {
        var config = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.Provider == provider
                && c.ConfigurationPurpose == "collection")
            .OrderBy(c => c.IsActive ? 0 : 1)
            .ThenBy(c => c.ServiceLabel == "" ? 0 : 1).ThenBy(c => c.ServiceLabel)
            .FirstOrDefaultAsync(ct);

        return config is null ? null : CreateGateway(provider, ToPluggableConfig(config));
    }

    public async Task<IReadOnlyList<TenantPluggableGateway>> GetPluggableGatewaysAsync(
        Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct)
    {
        var configs = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.Provider == provider)
            .OrderBy(item => item.ConfigurationPurpose == "collection" ? 0 : 1)
            .ThenBy(item => item.IsActive || item.IsThirdPartyPaymentActive ? 0 : 1)
            .ThenBy(item => item.ServiceLabel == "" ? 0 : 1)
            .ThenBy(item => item.ServiceLabel)
            .ToListAsync(ct);

        return configs
            .Select(config => new TenantPluggableGateway(
                config.Id,
                config.ConfigurationPurpose,
                CreateGateway(provider, ToPluggableConfig(config))))
            .ToList();
    }

    public IPaymentGateway CreateGateway(PaymentGatewayProvider provider, PluggableGatewayConfig config) => provider switch
    {
        PaymentGatewayProvider.Eganow => new EganowPaymentGateway(
            config,
            _httpClientFactory.CreateClient("EganowGateway"),
            _loggerFactory.CreateLogger<EganowPaymentGateway>()),
        PaymentGatewayProvider.Hubtel => new HubtelPaymentGateway(config, _httpClientFactory.CreateClient("HubtelGateway")),
        PaymentGatewayProvider.Paystack => new PaystackPaymentGateway(config, _httpClientFactory.CreateClient("PaystackGateway")),
        _ => throw new InvalidOperationException($"Unhandled payment gateway provider '{provider}'.")
    };

    private static PluggableGatewayConfig ToPluggableConfig(TenantPaymentGatewayConfig c) =>
        new(c.TenantId, c.ApiUsername, c.ApiPassword, c.XAuth, c.WebhookUrl, c.ApiBaseUrl,
            c.PayoutApiUsername, c.PayoutApiPassword, c.PayoutXAuth);
}

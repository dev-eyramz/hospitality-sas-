using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
    // Payout account credentials (Eganow uses separate accounts for
    /// collections and payouts). When these are NULL, the gateway
    /// falls back to the main credentials.
    string? PayoutApiUsername = null,
    string? PayoutApiPassword = null,
    string? PayoutXAuth = null
);

/// <summary>
/// Resolves the IPaymentGateway a given tenant should use: their own
/// pluggable provider (Eganow/Hubtel/Paystack) if the platform admin
/// has configured and activated one via
/// PlatformAdminPaymentGatewayService, otherwise the platform-wide
/// gateway registered in Program.cs (Stripe, or an unavailable-gateway
/// implementation when no provider is configured) — same behavior every tenant got before this
/// factory existed, so tenants nobody has configured a pluggable
/// gateway for are unaffected.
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

    /// <summary>
    /// Used by the pluggable-provider webhook endpoints (which know
    /// the tenant and provider from the callback URL path, not from
    /// verified payload metadata the way Stripe's single-endpoint
    /// design allows — see EganowPaymentGateway's doc comment) to
    /// build the exact gateway instance that can verify a specific
    /// tenant+provider's inbound webhook.
    /// </summary>
    Task<IPaymentGateway?> GetPluggableGatewayAsync(Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct);
}

public class PaymentGatewayFactory : IPaymentGatewayFactory
{
    private readonly AppDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IPaymentGateway _defaultGateway;

    public PaymentGatewayFactory(AppDbContext db, IHttpClientFactory httpClientFactory, IPaymentGateway defaultGateway)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _defaultGateway = defaultGateway;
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
            .Where(c => c.TenantId == tenantId && c.IsActive)
            // Deterministic pick when a tenant has multiple active rows
            // for the same provider (multi-service Eganow credentials —
            // see migration's KNOWN REMAINING GAP note): the ''
            // (default/primary) service_label wins over a named one,
            // rather than depending on DB row order.
            .OrderBy(c => c.ServiceLabel == "" ? 0 : 1).ThenBy(c => c.ServiceLabel)
            .FirstOrDefaultAsync(ct);

        if (config is null)
            return _defaultGateway;

        return Build(config.Provider, ToPluggableConfig(config));
    }

    public async Task<IPaymentGateway?> GetPluggableGatewayAsync(Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct)
    {
        var config = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.Provider == provider)
            .OrderBy(c => c.IsActive ? 0 : 1)
            .ThenBy(c => c.ServiceLabel == "" ? 0 : 1).ThenBy(c => c.ServiceLabel)
            .FirstOrDefaultAsync(ct);

        return config is null ? null : Build(provider, ToPluggableConfig(config));
    }

    private IPaymentGateway Build(PaymentGatewayProvider provider, PluggableGatewayConfig config) => provider switch
    {
        PaymentGatewayProvider.Eganow => new EganowPaymentGateway(config, _httpClientFactory.CreateClient("EganowGateway")),
        PaymentGatewayProvider.Hubtel => new HubtelPaymentGateway(config, _httpClientFactory.CreateClient("HubtelGateway")),
        PaymentGatewayProvider.Paystack => new PaystackPaymentGateway(config, _httpClientFactory.CreateClient("PaystackGateway")),
        _ => throw new InvalidOperationException($"Unhandled payment gateway provider '{provider}'.")
    };

    private static PluggableGatewayConfig ToPluggableConfig(TenantPaymentGatewayConfig c) =>
        new(c.TenantId, c.ApiUsername, c.ApiPassword, c.XAuth, c.WebhookUrl, c.PayoutApiUsername, c.PayoutApiPassword, c.PayoutXAuth);
}

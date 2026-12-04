using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record PaymentGatewayConfigDto(
    Guid Id, Guid TenantId, string Provider, string Purpose, string ServiceLabel, string? ApiBaseUrl, string? ApiUsername,
    bool HasApiPassword, bool HasXAuth, bool HasPayoutApiPassword, bool HasPayoutXAuth,
    string? WebhookUrl, bool IsActive, bool IsThirdPartyPaymentActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public record UpsertPaymentGatewayConfigRequest(
    string Provider, string? ServiceLabel, string? ApiBaseUrl, string? ApiUsername, string? ApiPassword,
    string? XAuth, string? WebhookUrl, string? PayoutApiUsername, string? PayoutApiPassword, string? PayoutXAuth,
    string Purpose = "collection");

public record TenantPaymentRoutingDto(string Mode);

/// <summary>
/// The platform admin's "wire tenant X to Eganow/Hubtel/Paystack"
/// screen — CRUD over tenant_payment_gateway_configs
/// (033_tenant_payment_gateway_configs.sql). Same cross-tenant,
/// non-RLS access pattern as PlatformAdminTenantService's reads/writes
/// of `tenants` and `tenant_feature_flags`: this table was deliberately
/// not RLS-scoped, so no ITenantContext.Set(...) impersonation is
/// needed here the way OnboardAsync needs it for venues/user_accounts.
///
/// NEVER returns ApiPassword or XAuth in a DTO — see
/// PaymentGatewayConfigDto's Has* booleans. A platform admin can see
/// THAT a secret is set and replace it, never read the value back.
/// This mirrors how OnboardTenantRequest currently still does hand the
/// owner's plaintext password back once (flagged in that class's doc
/// comment as a gap) — this class doesn't repeat that pattern for
/// gateway credentials, which are a materially bigger blast radius
/// (another business's live payment credentials, not a fresh account's
/// own login).
/// </summary>
public class PlatformAdminPaymentGatewayService
{
    private readonly AppDbContext _db;
    private readonly PlatformAdminAuditLogger _auditLogger;

    public PlatformAdminPaymentGatewayService(AppDbContext db, PlatformAdminAuditLogger auditLogger)
    {
        _db = db;
        _auditLogger = auditLogger;
    }

    public async Task<List<PaymentGatewayConfigDto>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        return await _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .OrderBy(c => c.Provider)
            .Select(c => ToDto(c))
            .ToListAsync(ct);
    }

    public async Task<TenantPaymentRoutingDto?> GetRoutingAsync(Guid tenantId, CancellationToken ct)
    {
        var mode = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.PaymentRoutingMode)
            .FirstOrDefaultAsync(ct);
        return mode is null ? null : new TenantPaymentRoutingDto(mode);
    }

    public async Task<(bool Success, string? Error, TenantPaymentRoutingDto? Routing)> SetRoutingAsync(
        Guid actorAdminId, Guid tenantId, string? mode, CancellationToken ct)
    {
        var normalizedMode = mode?.Trim().ToLowerInvariant();
        if (normalizedMode is not ("tenant" or "third_party"))
            return (false, "Payment routing mode must be tenant or third_party.", null);

        var tenant = await _db.Tenants.FirstOrDefaultAsync(item => item.Id == tenantId, ct);
        if (tenant is null)
            return (false, "Tenant not found.", null);

        tenant.PaymentRoutingMode = normalizedMode;
        await _db.SaveChangesAsync(ct);
        await _auditLogger.LogAsync(actorAdminId, "tenants", tenantId, "UPDATE", tenantId,
            newData: new { PaymentRoutingMode = normalizedMode }, ct);
        return (true, null, new TenantPaymentRoutingDto(normalizedMode));
    }

    /// <summary>
    /// Creates the tenant's config for this (provider, serviceLabel)
    /// pair if none exists, otherwise updates it — same "one row per
    /// (tenant, provider, service_label), re-saving the same triple
    /// updates it" behavior the unique index enforces at the DB level.
    /// serviceLabel defaults to '' — leave it unset for Hubtel/Paystack
    /// (one account-wide credential) and for an Eganow tenant using
    /// only one service; set it (e.g. "USD 3DS") to add an ADDITIONAL
    /// Eganow credential set alongside others for the same tenant —
    /// see migration's doc comment on why Eganow needs this. A null
    /// field elsewhere in the request leaves that field unchanged on
    /// an existing row (same partial-update convention as
    /// PlatformAdminTenantService.UpdateAsync) so re-activating a
    /// provider doesn't require re-entering credentials that were
    /// already saved.
    /// </summary>
    public async Task<(bool Success, string? Error, PaymentGatewayConfigDto? Config)> UpsertAsync(
        Guid actorAdminId, Guid tenantId, UpsertPaymentGatewayConfigRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<PaymentGatewayProvider>(request.Provider, true, out var provider))
            return (false, $"Unknown payment gateway provider '{request.Provider}'.", null);
        var purpose = string.IsNullOrWhiteSpace(request.Purpose)
            ? "collection"
            : request.Purpose.Trim().ToLowerInvariant();
        if (purpose is not ("collection" or "third_party"))
            return (false, "Gateway purpose must be collection or third_party.", null);

        var tenantExists = await _db.Tenants.AsNoTracking().AnyAsync(t => t.Id == tenantId, ct);
        if (!tenantExists)
            return (false, "Tenant not found.", null);

        var serviceLabel = request.ServiceLabel ?? string.Empty;
        var config = await _db.TenantPaymentGatewayConfigs
            .FirstOrDefaultAsync(c => c.TenantId == tenantId && c.Provider == provider
                && c.ConfigurationPurpose == purpose && c.ServiceLabel == serviceLabel, ct);
        var validationError = Validate(provider, request, config, purpose);
        if (validationError is not null)
            return (false, validationError, null);

        var isNew = config is null;
        if (config is null)
        {
            config = new TenantPaymentGatewayConfig
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Provider = provider,
                ConfigurationPurpose = purpose,
                ServiceLabel = serviceLabel,
                IsActive = purpose == "collection",
                CreatedAt = DateTimeOffset.UtcNow
            };
            _db.TenantPaymentGatewayConfigs.Add(config);
        }

        if (!string.IsNullOrWhiteSpace(request.ApiBaseUrl)) config.ApiBaseUrl = request.ApiBaseUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(request.ApiUsername)) config.ApiUsername = request.ApiUsername.Trim();
        if (!string.IsNullOrWhiteSpace(request.ApiPassword)) config.ApiPassword = request.ApiPassword;
        if (!string.IsNullOrWhiteSpace(request.XAuth)) config.XAuth = request.XAuth;
        if (request.WebhookUrl is not null) config.WebhookUrl = request.WebhookUrl;
        if (!string.IsNullOrWhiteSpace(request.PayoutApiUsername)) config.PayoutApiUsername = request.PayoutApiUsername.Trim();
        if (!string.IsNullOrWhiteSpace(request.PayoutApiPassword)) config.PayoutApiPassword = request.PayoutApiPassword;
        if (!string.IsNullOrWhiteSpace(request.PayoutXAuth)) config.PayoutXAuth = request.PayoutXAuth;
        if (purpose == "third_party")
        {
            config.IsThirdPartyPaymentActive = true;
            var otherThirdPartyConfigs = await _db.TenantPaymentGatewayConfigs
                .Where(item => item.TenantId == tenantId && item.Id != config.Id
                    && item.ConfigurationPurpose == "third_party" && item.IsThirdPartyPaymentActive)
                .ToListAsync(ct);
            foreach (var other in otherThirdPartyConfigs)
            {
                other.IsThirdPartyPaymentActive = false;
                other.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
        else if (config.IsActive)
        {
            var otherProviderConfigs = await _db.TenantPaymentGatewayConfigs
                .Where(item => item.TenantId == tenantId && item.ConfigurationPurpose == "collection"
                    && item.Provider != provider && item.IsActive)
                .ToListAsync(ct);
            foreach (var other in otherProviderConfigs)
            {
                other.IsActive = false;
                other.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
        config.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);

        // Deliberately does NOT log ApiPassword/XAuth values — see
        // class doc comment. "A config was created/updated" is the
        // useful, safe audit fact; the secret itself never belongs in
        // audit_logs.new_data.
        await _auditLogger.LogAsync(actorAdminId, "tenant_payment_gateway_configs", config.Id,
            isNew ? "INSERT" : "UPDATE", tenantId,
            newData: new { config.Id, TenantId = tenantId, Provider = provider.ToString(),
                config.ConfigurationPurpose, ServiceLabel = serviceLabel, config.IsActive,
                config.IsThirdPartyPaymentActive, HasWebhookUrl = config.WebhookUrl is not null }, ct);

        return (true, null, ToDto(config));
    }

    /// <summary>
    /// Only one provider is active for a tenant at a time. Multiple
    /// Eganow service-label configurations remain active together
    /// because they are credentials for the same provider.
    /// </summary>
    public async Task<bool> SetActiveAsync(Guid actorAdminId, Guid tenantId, Guid configId, bool isActive, CancellationToken ct)
    {
        var config = await _db.TenantPaymentGatewayConfigs.FirstOrDefaultAsync(c => c.Id == configId && c.TenantId == tenantId, ct);
        if (config is null || config.ConfigurationPurpose != "collection") return false;

        config.IsActive = isActive;
        if (isActive)
        {
            var otherProviderConfigs = await _db.TenantPaymentGatewayConfigs
                .Where(item => item.TenantId == tenantId && item.ConfigurationPurpose == "collection"
                    && item.Provider != config.Provider && item.IsActive)
                .ToListAsync(ct);
            foreach (var other in otherProviderConfigs)
            {
                other.IsActive = false;
                other.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
        config.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_payment_gateway_configs", config.Id, "UPDATE", tenantId,
            newData: new { config.Id, TenantId = tenantId, Provider = config.Provider.ToString(), IsActive = isActive }, ct);

        return true;
    }

    public async Task<bool> SetThirdPartyPaymentActiveAsync(
        Guid actorAdminId, Guid tenantId, Guid configId, bool isActive, CancellationToken ct)
    {
        var config = await _db.TenantPaymentGatewayConfigs
            .FirstOrDefaultAsync(c => c.Id == configId && c.TenantId == tenantId, ct);
        if (config is null || config.ConfigurationPurpose != "third_party") return false;

        config.IsThirdPartyPaymentActive = isActive;
        if (isActive)
        {
            var otherThirdPartyConfigs = await _db.TenantPaymentGatewayConfigs
                .Where(item => item.TenantId == tenantId && item.Id != config.Id
                    && item.ConfigurationPurpose == "third_party" && item.IsThirdPartyPaymentActive)
                .ToListAsync(ct);
            foreach (var other in otherThirdPartyConfigs)
            {
                other.IsThirdPartyPaymentActive = false;
                other.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
        config.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_payment_gateway_configs", config.Id, "UPDATE", tenantId,
            newData: new { config.Id, TenantId = tenantId, Provider = config.Provider.ToString(),
                config.ConfigurationPurpose, config.IsThirdPartyPaymentActive }, ct);

        return true;
    }

    public async Task<bool> DeleteAsync(Guid actorAdminId, Guid tenantId, Guid configId, CancellationToken ct)
    {
        var config = await _db.TenantPaymentGatewayConfigs.FirstOrDefaultAsync(c => c.Id == configId && c.TenantId == tenantId, ct);
        if (config is null) return false;

        _db.TenantPaymentGatewayConfigs.Remove(config);
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_payment_gateway_configs", config.Id, "DELETE", tenantId,
            newData: new { config.Id, TenantId = tenantId, Provider = config.Provider.ToString() }, ct);

        return true;
    }

    /// <summary>
    /// Each provider's gateway constructor throws on the fields it
    /// actually requires (see EganowPaymentGateway/HubtelPaymentGateway's
    /// requiring ApiUsername+ApiPassword+XAuth vs
    /// PaystackPaymentGateway requiring only ApiPassword-as-secret-key)
    /// — validating here means a platform admin gets a clear 400 at
    /// save time instead of the gateway construction throwing the
    /// first time a tenant on this config tries to pay.
    /// </summary>
    private static string? Validate(
        PaymentGatewayProvider provider, UpsertPaymentGatewayConfigRequest request, TenantPaymentGatewayConfig? existing,
        string purpose)
    {
        var apiUsername = string.IsNullOrWhiteSpace(request.ApiUsername) ? existing?.ApiUsername : request.ApiUsername;
        var apiPassword = string.IsNullOrWhiteSpace(request.ApiPassword) ? existing?.ApiPassword : request.ApiPassword;
        var xAuth = string.IsNullOrWhiteSpace(request.XAuth) ? existing?.XAuth : request.XAuth;
        var payoutXAuth = string.IsNullOrWhiteSpace(request.PayoutXAuth) ? existing?.PayoutXAuth : request.PayoutXAuth;
        var apiBaseUrl = string.IsNullOrWhiteSpace(request.ApiBaseUrl) ? existing?.ApiBaseUrl : request.ApiBaseUrl.Trim();

        if (provider is PaymentGatewayProvider.Eganow or PaymentGatewayProvider.Hubtel
            && (string.IsNullOrWhiteSpace(apiUsername) || string.IsNullOrWhiteSpace(apiPassword)))
            return $"{provider} requires both an API username and an API password.";
        if (provider == PaymentGatewayProvider.Eganow)
        {
            if (string.IsNullOrWhiteSpace(xAuth))
                return "Eganow requires an x-Auth value.";
            if (!Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment)
                || uri.AbsolutePath != "/"
                || uri.Host.Contains("sandbox", StringComparison.OrdinalIgnoreCase))
                return "Eganow requires a configured production HTTPS API base URL.";
        }
        if (provider == PaymentGatewayProvider.Hubtel
            && (purpose == "third_party" ? string.IsNullOrWhiteSpace(payoutXAuth) : string.IsNullOrWhiteSpace(xAuth)))
            return purpose == "third_party"
                ? "Hubtel third-party payments require a disbursement merchant account number."
                : "Hubtel requires a merchant account number (POS sales number) in the xAuth field.";
        if (provider == PaymentGatewayProvider.Paystack && string.IsNullOrWhiteSpace(apiPassword))
            return "Paystack requires a secret key (submitted as apiPassword).";
        return null;
    }

    private static PaymentGatewayConfigDto ToDto(TenantPaymentGatewayConfig c) => new(
        c.Id, c.TenantId, c.Provider.ToString(), c.ConfigurationPurpose, c.ServiceLabel, c.ApiBaseUrl, c.ApiUsername,
        HasApiPassword: !string.IsNullOrEmpty(c.ApiPassword), HasXAuth: !string.IsNullOrEmpty(c.XAuth),
        HasPayoutApiPassword: !string.IsNullOrEmpty(c.PayoutApiPassword), HasPayoutXAuth: !string.IsNullOrEmpty(c.PayoutXAuth),
        c.WebhookUrl, c.IsActive, c.IsThirdPartyPaymentActive, c.CreatedAt, c.UpdatedAt);
}

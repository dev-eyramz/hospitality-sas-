using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record PaymentGatewayConfigDto(
    Guid Id, Guid TenantId, string Provider, string ServiceLabel, string? ApiUsername, bool HasApiPassword,
    bool HasXAuth, string? WebhookUrl, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public record UpsertPaymentGatewayConfigRequest(
    string Provider, string? ServiceLabel, string? ApiUsername, string? ApiPassword, string? XAuth, string? WebhookUrl);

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

        var validationError = Validate(provider, request);
        if (validationError is not null)
            return (false, validationError, null);

        var tenantExists = await _db.Tenants.AsNoTracking().AnyAsync(t => t.Id == tenantId, ct);
        if (!tenantExists)
            return (false, "Tenant not found.", null);

        var serviceLabel = request.ServiceLabel ?? string.Empty;
        var config = await _db.TenantPaymentGatewayConfigs
            .FirstOrDefaultAsync(c => c.TenantId == tenantId && c.Provider == provider && c.ServiceLabel == serviceLabel, ct);
        var isNew = config is null;
        if (config is null)
        {
            config = new TenantPaymentGatewayConfig
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Provider = provider,
                ServiceLabel = serviceLabel,
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow
            };
            _db.TenantPaymentGatewayConfigs.Add(config);
        }

        if (request.ApiUsername is not null) config.ApiUsername = request.ApiUsername;
        if (request.ApiPassword is not null) config.ApiPassword = request.ApiPassword;
        if (request.XAuth is not null) config.XAuth = request.XAuth;
        if (request.WebhookUrl is not null) config.WebhookUrl = request.WebhookUrl;
        config.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);

        // Deliberately does NOT log ApiPassword/XAuth values — see
        // class doc comment. "A config was created/updated" is the
        // useful, safe audit fact; the secret itself never belongs in
        // audit_logs.new_data.
        await _auditLogger.LogAsync(actorAdminId, "tenant_payment_gateway_configs", config.Id,
            isNew ? "INSERT" : "UPDATE", tenantId,
            newData: new { config.Id, TenantId = tenantId, Provider = provider.ToString(), ServiceLabel = serviceLabel, config.IsActive, HasWebhookUrl = config.WebhookUrl is not null }, ct);

        return (true, null, ToDto(config));
    }

    /// <summary>
    /// Activating one provider does NOT automatically deactivate any
    /// other configured provider for the tenant — see the migration's
    /// "exactly one active" note. If a tenant somehow ends up with two
    /// active configs, PaymentGatewayFactory.GetGatewayAsync takes
    /// whichever the query returns first (undefined which), which is a
    /// real gap: the platform admin UI should prevent this by
    /// deactivating the previous provider as part of activating a new
    /// one, but that workflow guarantee doesn't exist at this layer
    /// yet.
    /// </summary>
    public async Task<bool> SetActiveAsync(Guid actorAdminId, Guid tenantId, Guid configId, bool isActive, CancellationToken ct)
    {
        var config = await _db.TenantPaymentGatewayConfigs.FirstOrDefaultAsync(c => c.Id == configId && c.TenantId == tenantId, ct);
        if (config is null) return false;

        config.IsActive = isActive;
        config.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_payment_gateway_configs", config.Id, "UPDATE", tenantId,
            newData: new { config.Id, TenantId = tenantId, Provider = config.Provider.ToString(), IsActive = isActive }, ct);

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
    private static string? Validate(PaymentGatewayProvider provider, UpsertPaymentGatewayConfigRequest request) => provider switch
    {
        PaymentGatewayProvider.Eganow or PaymentGatewayProvider.Hubtel
            when string.IsNullOrWhiteSpace(request.ApiUsername) || string.IsNullOrWhiteSpace(request.ApiPassword)
            => $"{provider} requires both an API username and an API password.",
        PaymentGatewayProvider.Eganow when string.IsNullOrWhiteSpace(request.XAuth)
            => "Eganow requires an x-Auth value.",
        // Hubtel reuses the XAuth field to store the merchant account
        // number (POS sales number) — it's the {accountnumber} in the
        // Receive Money endpoint URL. See HubtelPaymentGateway's doc
        // comment for why this field is repurposed rather than adding
        // a new column.
        PaymentGatewayProvider.Hubtel when string.IsNullOrWhiteSpace(request.XAuth)
            => "Hubtel requires a merchant account number (POS sales number) in the xAuth field.",
        PaymentGatewayProvider.Paystack when string.IsNullOrWhiteSpace(request.ApiPassword)
            => "Paystack requires a secret key (submitted as apiPassword).",
        _ => null
    };

    private static PaymentGatewayConfigDto ToDto(TenantPaymentGatewayConfig c) => new(
        c.Id, c.TenantId, c.Provider.ToString(), c.ServiceLabel, c.ApiUsername,
        HasApiPassword: c.ApiPassword is not null, HasXAuth: c.XAuth is not null,
        c.WebhookUrl, c.IsActive, c.CreatedAt, c.UpdatedAt);
}

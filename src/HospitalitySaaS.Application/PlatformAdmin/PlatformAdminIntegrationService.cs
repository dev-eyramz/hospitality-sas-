using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record IntegrationConfigDto(
    Guid Id, Guid TenantId, string IntegrationType, string Provider,
    JsonElement ConfigJson, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public record UpsertIntegrationConfigRequest(
    string IntegrationType, string Provider, JsonElement? ConfigJson);

/// <summary>
/// The platform admin's "configure tenant X's email/SMS/map/webhook
/// integrations" screen — CRUD over tenant_integration_configs
/// (052_tenant_integration_configs.sql). Same cross-tenant, non-RLS
/// access pattern as PlatformAdminPaymentGatewayService: this table
/// was deliberately not RLS-scoped, so no ITenantContext.Set(...)
/// impersonation is needed here.
///
/// NEVER returns raw secret values from config_json in a way that
/// exposes them to the UI without intent — the DTO returns the full
/// config_json as-is, which the platform admin entered. This is a
/// known gap matching tenant_payment_gateway_configs: config_json may
/// contain API keys, passwords, tokens. Encrypting at rest is a
/// future improvement.
/// </summary>
public class PlatformAdminIntegrationService
{
    private readonly AppDbContext _db;
    private readonly PlatformAdminAuditLogger _auditLogger;

    public PlatformAdminIntegrationService(AppDbContext db, PlatformAdminAuditLogger auditLogger)
    {
        _db = db;
        _auditLogger = auditLogger;
    }

    public async Task<List<IntegrationConfigDto>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        return await _db.TenantIntegrationConfigs.AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .OrderBy(c => c.IntegrationType)
            .ThenBy(c => c.Provider)
            .Select(c => ToDto(c))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Creates or updates the tenant's config for the given
    /// (integrationType, provider) pair. ConfigJson replaces the
    /// entire JSON blob on update (not a merge) — the UI sends the
    /// full form state each time.
    /// </summary>
    public async Task<(bool Success, string? Error, IntegrationConfigDto? Config)> UpsertAsync(
        Guid actorAdminId, Guid tenantId, UpsertIntegrationConfigRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IntegrationType))
            return (false, "Integration type is required.", null);
        if (string.IsNullOrWhiteSpace(request.Provider))
            return (false, "Provider is required.", null);

        var tenantExists = await _db.Tenants.AsNoTracking().AnyAsync(t => t.Id == tenantId, ct);
        if (!tenantExists)
            return (false, "Tenant not found.", null);

        var config = await _db.TenantIntegrationConfigs
            .FirstOrDefaultAsync(c => c.TenantId == tenantId
                && c.IntegrationType == request.IntegrationType
                && c.Provider == request.Provider, ct);

        var isNew = config is null;
        if (config is null)
        {
            config = new TenantIntegrationConfig
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                IntegrationType = request.IntegrationType,
                Provider = request.Provider,
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow
            };
            _db.TenantIntegrationConfigs.Add(config);
        }

        var submittedConfig = request.ConfigJson?.Deserialize<Dictionary<string, JsonElement>>()
            ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var existingConfig = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            config.ConfigJson ?? "{}",
            new JsonSerializerOptions()) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (var secretKey in new[] { "apiKey", "password", "authToken" })
        {
            if ((!submittedConfig.TryGetValue(secretKey, out var submittedSecret)
                    || string.IsNullOrWhiteSpace(submittedSecret.GetString()))
                && existingConfig.TryGetValue(secretKey, out var existingSecret))
            {
                submittedConfig[secretKey] = existingSecret;
            }
        }

        if (request.IntegrationType.Equals("Email", StringComparison.OrdinalIgnoreCase)
            && request.Provider.Equals("Lettr", StringComparison.OrdinalIgnoreCase))
        {
            if (!submittedConfig.TryGetValue("apiKey", out var apiKey)
                || string.IsNullOrWhiteSpace(apiKey.GetString()))
                return (false, "Lettr API Key is required.", null);
            if (!submittedConfig.TryGetValue("fromAddress", out var fromAddress)
                || string.IsNullOrWhiteSpace(fromAddress.GetString()))
                return (false, "Lettr verified From Address is required.", null);
        }

        config.ConfigJson = JsonSerializer.Serialize(submittedConfig);
        config.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_integration_configs", config.Id,
            isNew ? "INSERT" : "UPDATE", tenantId,
            newData: new { config.Id, TenantId = tenantId, config.IntegrationType, config.Provider, config.IsActive }, ct);

        return (true, null, ToDto(config));
    }

    public async Task<bool> SetActiveAsync(Guid actorAdminId, Guid tenantId, Guid configId, bool isActive, CancellationToken ct)
    {
        var config = await _db.TenantIntegrationConfigs.FirstOrDefaultAsync(c => c.Id == configId && c.TenantId == tenantId, ct);
        if (config is null) return false;

        config.IsActive = isActive;
        config.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_integration_configs", config.Id, "UPDATE", tenantId,
            newData: new { config.Id, TenantId = tenantId, config.IntegrationType, config.Provider, IsActive = isActive }, ct);

        return true;
    }

    public async Task<bool> DeleteAsync(Guid actorAdminId, Guid tenantId, Guid configId, CancellationToken ct)
    {
        var config = await _db.TenantIntegrationConfigs.FirstOrDefaultAsync(c => c.Id == configId && c.TenantId == tenantId, ct);
        if (config is null) return false;

        _db.TenantIntegrationConfigs.Remove(config);
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_integration_configs", config.Id, "DELETE", tenantId,
            newData: new { config.Id, TenantId = tenantId, config.IntegrationType, config.Provider }, ct);

        return true;
    }

    private static IntegrationConfigDto ToDto(TenantIntegrationConfig c) => new(
        c.Id, c.TenantId, c.IntegrationType, c.Provider,
        JsonDocument.Parse(c.ConfigJson ?? "{}").RootElement,
        c.IsActive, c.CreatedAt, c.UpdatedAt);
}

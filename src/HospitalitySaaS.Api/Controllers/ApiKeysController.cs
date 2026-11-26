using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record ApiKeyDto(Guid Id, string Name, string Role, bool IsActive, DateTimeOffset? ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset CreatedAt);
public record CreateApiKeyDto(string Name, UserRole Role, DateTimeOffset? ExpiresAt);

/// <summary>
/// Owner-only — an API key can authenticate AS whatever role it's
/// granted (see 046_api_keys.sql's doc comment), so issuing one is at
/// least as sensitive as ChangeRoleAsync, which has the same
/// restriction.
/// </summary>
[ApiController]
[Route("api/v1/api-keys")]
[Authorize(Roles = "Owner")]
[RequireModuleEntitlement("integrations_api_webhooks")]
public class ApiKeysController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public ApiKeysController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var keys = await _db.Set<ApiKey>().AsNoTracking()
            .Where(k => k.TenantId == _tenantContext.TenantId)
            .OrderByDescending(k => k.CreatedAt)
            .Select(k => new ApiKeyDto(k.Id, k.Name, k.Role.ToString(), k.IsActive, k.ExpiresAt, k.LastUsedAt, k.CreatedAt))
            .ToListAsync(ct);

        return Ok(keys);
    }

    /// <summary>
    /// The ONLY response that ever includes the raw key — same
    /// show-once convention as WebhookSubscriptionsController.Create.
    /// If it's lost, revoke this key and create a new one.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateApiKeyDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });
        if (dto.Role == UserRole.Owner)
            return BadRequest(new { error = "API keys cannot be granted Owner access. Use a user account for owner-only operations." });

        var rawKey = $"hsk_{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}"; // "hsk_" prefix (Hospitality-SaaS Key) so a leaked key is grep-able/recognizable in logs, same idea as Stripe's "sk_"/"pk_" prefixes
        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawKey)));

        var apiKey = new ApiKey
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Name = dto.Name,
            KeyHash = keyHash,
            Role = dto.Role,
            IsActive = true,
            ExpiresAt = dto.ExpiresAt,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<ApiKey>().Add(apiKey);
        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            apiKey.Id, apiKey.Name, Role = apiKey.Role.ToString(), apiKey.ExpiresAt,
            key = rawKey // shown once — see doc comment
        });
    }

    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var apiKey = await _db.Set<ApiKey>().FirstOrDefaultAsync(k => k.Id == id && k.TenantId == _tenantContext.TenantId, ct);
        if (apiKey is null)
            return NotFound();

        apiKey.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var apiKey = await _db.Set<ApiKey>().FirstOrDefaultAsync(k => k.Id == id && k.TenantId == _tenantContext.TenantId, ct);
        if (apiKey is null)
            return NotFound();

        _db.Set<ApiKey>().Remove(apiKey);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}

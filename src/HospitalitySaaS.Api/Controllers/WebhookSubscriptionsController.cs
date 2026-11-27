using System.Security.Cryptography;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Infrastructure.Outbox;

namespace HospitalitySaaS.Api.Controllers;

public record WebhookSubscriptionDto(Guid Id, string Url, string EventTypes, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public record CreateWebhookSubscriptionDto(string Url, string EventTypes);
public record UpdateWebhookSubscriptionDto(string? Url, string? EventTypes, bool? IsActive);
public record WebhookDeliveryAttemptDto(Guid Id, Guid OutboxEventId, string EventType, bool Success, int? ResponseStatusCode, string? Error, DateTimeOffset AttemptedAt, string? RequestHeadersJson, string? RequestBodySnippet, string? ResponseBodySnippet, int? DurationMs);

/// <summary>
/// Owner/Manager-only, same as any other tenant-configuration surface
/// — this is where a tenant registers their own endpoint to receive
/// this platform's events. See 045_webhook_subscriptions.sql and
/// WebhookOutboxEventSender for the delivery side.
/// </summary>
[ApiController]
[Route("api/v1/webhooks")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("integrations_api_webhooks")]
public class WebhookSubscriptionsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public WebhookSubscriptionsController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var subs = await _db.Set<WebhookSubscription>().AsNoTracking()
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new WebhookSubscriptionDto(s.Id, s.Url, s.EventTypes, s.IsActive, s.CreatedAt, s.UpdatedAt))
            .ToListAsync(ct);

        return Ok(subs);
    }

    /// <summary>
    /// The ONLY response that ever includes the signing secret — see
    /// AuthController-style "show a secret exactly once at creation"
    /// convention used elsewhere in this codebase (e.g. platform admin
    /// credential generation). List/Get never return it again; if it's
    /// lost, the only recovery is deleting this subscription and
    /// creating a new one (no "regenerate secret" endpoint — a real,
    /// deliberately small surface for this first pass).
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateWebhookSubscriptionDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        if (!WebhookDestinationPolicy.TryParseHttpsUri(dto.Url, out _))
            return BadRequest(new { error = "Url must be an absolute HTTPS URL without embedded credentials or a private IP address." });

        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        var subscription = new WebhookSubscription
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Url = dto.Url,
            Secret = secret,
            EventTypes = dto.EventTypes,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<WebhookSubscription>().Add(subscription);
        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            subscription.Id, subscription.Url, subscription.EventTypes, subscription.IsActive,
            secret // shown once — see doc comment
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateWebhookSubscriptionDto dto, CancellationToken ct)
    {
        var subscription = await _db.Set<WebhookSubscription>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (subscription is null)
            return NotFound();

        if (dto.Url is not null)
        {
            if (!WebhookDestinationPolicy.TryParseHttpsUri(dto.Url, out _))
                return BadRequest(new { error = "Url must be an absolute HTTPS URL without embedded credentials or a private IP address." });
            subscription.Url = dto.Url;
        }
        if (dto.EventTypes is not null) subscription.EventTypes = dto.EventTypes;
        if (dto.IsActive is not null) subscription.IsActive = dto.IsActive.Value;
        subscription.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var subscription = await _db.Set<WebhookSubscription>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (subscription is null)
            return NotFound();

        _db.Set<WebhookSubscription>().Remove(subscription);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// "Did my webhook actually fire" visibility — see
    /// 045_webhook_subscriptions.sql's doc comment on why there's no
    /// automatic redelivery yet; this is how a tenant currently finds
    /// out a delivery failed at all.
    /// </summary>
    [HttpGet("{id:guid}/deliveries")]
    public async Task<IActionResult> ListDeliveries(Guid id, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var exists = await _db.Set<WebhookSubscription>().AsNoTracking().AnyAsync(s => s.Id == id, ct);
        if (!exists)
            return NotFound();

        var result = await _db.Set<WebhookDeliveryAttempt>().AsNoTracking()
            .Where(a => a.WebhookSubscriptionId == id)
            .OrderByDescending(a => a.AttemptedAt)
            .Select(a => new WebhookDeliveryAttemptDto(a.Id, a.OutboxEventId, a.EventType, a.Success, a.ResponseStatusCode, a.Error, a.AttemptedAt, a.RequestHeadersJson, a.RequestBodySnippet, a.ResponseBodySnippet, a.DurationMs))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }
}

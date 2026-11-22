using System.Security.Claims;
using HospitalitySaaS.Application.Notifications;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record PreviewTemplateRequest(Dictionary<string, string> SampleData);

/// <summary>
/// Manager/owner-only editor for the "pluggable config" side of
/// notifications — lets a tenant override any platform-default
/// template's copy per (key, channel, locale) without a code change
/// or a deploy. See NotificationTemplateService's doc comment for the
/// versioning model.
/// </summary>
[ApiController]
[Route("api/v1/notification-templates")]
[Authorize(Roles = "Owner,Manager")]
public class NotificationTemplatesController : ControllerBase
{
    private readonly NotificationTemplateService _templates;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public NotificationTemplatesController(NotificationTemplateService templates, AppDbContext db, ITenantContext tenantContext)
    {
        _templates = templates;
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> ListEffective(CancellationToken ct)
        => Ok(await _templates.ListEffectiveAsync(ct));

    [HttpGet("history")]
    public async Task<IActionResult> GetHistory([FromQuery] string templateKey, [FromQuery] NotificationChannel channel, [FromQuery] string locale = "en", CancellationToken ct = default)
        => Ok(await _templates.GetHistoryAsync(templateKey, channel, locale, ct));

    [HttpPost]
    public async Task<IActionResult> Save([FromBody] UpsertTemplateRequest request, CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var result = await _templates.SaveAsync(userId, request, ct);
        return result.Success ? Ok(new { templateId = result.TemplateId }) : BadRequest(new { error = result.Error });
    }

    [HttpDelete]
    public async Task<IActionResult> RemoveOverride([FromQuery] string templateKey, [FromQuery] NotificationChannel channel, [FromQuery] string locale, CancellationToken ct)
    {
        var result = await _templates.RemoveOverrideAsync(templateKey, channel, locale, ct);
        return result.Success ? Ok() : NotFound(new { error = result.Error });
    }

    /// <summary>Renders a specific template version against caller-supplied sample data — lets an editor UI show a live preview as an admin types, using the exact same renderer UnifiedNotificationDispatcher uses at send time (see NotificationTemplateService.Preview).</summary>
    [HttpPost("{id:guid}/preview")]
    public async Task<IActionResult> Preview(Guid id, [FromBody] PreviewTemplateRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        var template = await _db.NotificationTemplates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id && (t.TenantId == _tenantContext.TenantId || t.TenantId == null), ct);
        if (template is null)
            return NotFound();

        var (subject, body) = NotificationTemplateService.Preview(template, request.SampleData ?? new Dictionary<string, string>());
        return Ok(new { subject, body });
    }
}

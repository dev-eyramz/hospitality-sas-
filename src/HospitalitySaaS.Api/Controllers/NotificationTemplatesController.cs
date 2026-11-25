using System.Security.Claims;
using System.Text.Json;
using HospitalitySaaS.Application.Notifications;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record PreviewTemplateRequest(Dictionary<string, string> SampleData);
public record SendTestTemplateRequest(Dictionary<string, string> SampleData, string? Recipient);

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
[RequireModuleEntitlement("notifications_templates")]
public class NotificationTemplatesController : ControllerBase
{
    private readonly NotificationTemplateService _templates;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IEmailSenderFactory _emailSenderFactory;
    private readonly ISmsSenderFactory _smsSenderFactory;
    private readonly IPushSenderFactory _pushSenderFactory;

    public NotificationTemplatesController(
        NotificationTemplateService templates,
        AppDbContext db,
        ITenantContext tenantContext,
        IEmailSenderFactory emailSenderFactory,
        ISmsSenderFactory smsSenderFactory,
        IPushSenderFactory pushSenderFactory)
    {
        _templates = templates;
        _db = db;
        _tenantContext = tenantContext;
        _emailSenderFactory = emailSenderFactory;
        _smsSenderFactory = smsSenderFactory;
        _pushSenderFactory = pushSenderFactory;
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

    /// <summary>
    /// Sends a rendered test delivery for a specific template version using the
    /// same template renderer and per-tenant channel integrations used by the
    /// notification pipeline. Recipient meaning depends on channel: email address
    /// for Email, phone number for SMS, and user account id (or empty for the
    /// current user) for Push/In-App.
    /// </summary>
    [HttpPost("{id:guid}/send-test")]
    public async Task<IActionResult> SendTest(Guid id, [FromBody] SendTestTemplateRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        var tenantId = _tenantContext.TenantId.Value;
        var template = await _db.NotificationTemplates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id && (t.TenantId == tenantId || t.TenantId == null), ct);
        if (template is null)
            return NotFound();

        var data = request.SampleData ?? new Dictionary<string, string>();
        var (subject, body) = NotificationTemplateService.Preview(template, data);
        var recipient = request.Recipient?.Trim();

        switch (template.Channel)
        {
            case NotificationChannel.Email:
            {
                if (string.IsNullOrWhiteSpace(recipient))
                    return BadRequest(new { error = "Recipient email address is required for an Email template test." });
                var emailSender = await _emailSenderFactory.GetSenderAsync(ct);
                var emailResult = await emailSender.SendAsync(recipient, subject ?? "Notification", body, ct);
                if (!emailResult.Success)
                    return BadRequest(new { error = emailResult.Error ?? "Failed to send test email." });
                return Ok(new { channel = "Email", recipient, delivered = true, warnings = Array.Empty<string>(), message = $"Test email sent to {recipient}." });
            }

            case NotificationChannel.Push:
            {
                var userId = ResolveRecipientUserId(recipient);
                if (userId is null)
                    return BadRequest(new { error = "A valid recipient user id (or empty for the current user) is required for a Push template test." });

                var tokens = await _db.PushDeviceTokens.AsNoTracking()
                    .Where(t => t.TenantId == tenantId && t.UserAccountId == userId.Value && t.IsActive)
                    .ToListAsync(ct);
                if (tokens.Count == 0)
                    return BadRequest(new { error = "No active push device tokens were found for the selected user." });

                var title = template.Category;
                var delivered = 0;
                var errors = new List<string>();
                foreach (var token in tokens)
                {
                    var sender = await _pushSenderFactory.GetSenderAsync(tenantId, token.Provider, ct);
                    var pushResult = await sender.SendAsync(token.Token, title, body, data, ct);
                    if (pushResult.Success) delivered++;
                    else errors.Add(pushResult.Error ?? "Push send failed.");
                }

                if (delivered == 0)
                    return BadRequest(new { error = errors.FirstOrDefault() ?? "Failed to send test push notification." });

                return Ok(new { channel = "Push", recipient = userId.Value.ToString(), delivered = true, warnings = errors, message = $"Test push sent to {delivered} device(s)." });
            }

            case NotificationChannel.InApp:
            {
                var userId = ResolveRecipientUserId(recipient);
                if (userId is null)
                    return BadRequest(new { error = "A valid recipient user id (or empty for the current user) is required for an In-App template test." });

                var userExists = await _db.Set<UserAccount>().AsNoTracking()
                    .AnyAsync(u => u.Id == userId.Value && u.TenantId == tenantId, ct);
                if (!userExists)
                    return BadRequest(new { error = "Recipient user account was not found in this tenant." });

                var notification = new InAppNotification
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    UserAccountId = userId.Value,
                    Category = template.Category,
                    Title = template.Category,
                    Body = body,
                    DataJson = JsonSerializer.Serialize(data),
                    IsRead = false,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                _db.InAppNotifications.Add(notification);
                _db.Set<OutboxEvent>().Add(new OutboxEvent
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    EventType = "InAppNotification.Created",
                    Payload = JsonSerializer.Serialize(new
                    {
                        InAppNotificationId = notification.Id,
                        UserAccountId = userId.Value,
                        notification.Category,
                        notification.Title,
                        notification.Body,
                        notification.CreatedAt
                    }),
                    CreatedAt = DateTimeOffset.UtcNow
                });
                await _db.SaveChangesAsync(ct);
                return Ok(new { channel = "InApp", recipient = userId.Value.ToString(), delivered = true, warnings = Array.Empty<string>(), message = $"Test in-app notification created for user {userId.Value}." });
            }

            default:
                return BadRequest(new { error = $"Unsupported notification channel '{template.Channel}'." });
        }
    }

    private Guid? ResolveRecipientUserId(string? recipient)
    {
        if (!string.IsNullOrWhiteSpace(recipient))
            return Guid.TryParse(recipient, out var parsed) ? parsed : null;

        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(claim, out var current) ? current : null;
    }
}

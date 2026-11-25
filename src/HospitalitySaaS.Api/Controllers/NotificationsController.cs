using System.Security.Claims;
using HospitalitySaaS.Application.Notifications;
using HospitalitySaaS.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Everything a signed-in user needs for their own notifications:
/// the in-app inbox, push device registration, and channel
/// preferences. Deliberately self-service only — every method here
/// scopes to the CALLER's own userAccountId (from the JWT's
/// NameIdentifier claim), never a client-supplied id. Managing OTHER
/// users' notifications (e.g. sending an announcement) is a separate,
/// role-gated endpoint below (PublishAnnouncement) — everything else
/// in this controller a user can only ever act on for themselves.
/// </summary>
[ApiController]
[Route("api/v1/notifications")]
[Authorize]
[RequireModuleEntitlement("notifications_templates")]
public class NotificationsController : ControllerBase
{
    private readonly InAppNotificationService _inbox;
    private readonly PushDeviceService _devices;
    private readonly NotificationPreferenceService _preferences;

    public NotificationsController(InAppNotificationService inbox, PushDeviceService devices, NotificationPreferenceService preferences)
    {
        _inbox = inbox;
        _devices = devices;
        _preferences = preferences;
    }

    private Guid? CurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    // ---- Inbox ----

    [HttpGet]
    public async Task<IActionResult> GetInbox([FromQuery] int skip = 0, [FromQuery] int take = 25, [FromQuery] bool unreadOnly = false, CancellationToken ct = default)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var page = await _inbox.GetInboxAsync(userId.Value, Math.Max(skip, 0), take, unreadOnly, ct);
        return Ok(page);
    }

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var result = await _inbox.MarkReadAsync(userId.Value, id, ct);
        return result.Success ? Ok() : NotFound(new { error = result.Error });
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var count = await _inbox.MarkAllReadAsync(userId.Value, ct);
        return Ok(new { markedCount = count });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var result = await _inbox.DeleteAsync(userId.Value, id, ct);
        return result.Success ? Ok() : NotFound(new { error = result.Error });
    }

    /// <summary>Manager/owner broadcast to a chosen set of staff — the one non-self-service action in this controller, hence the role gate.</summary>
    [HttpPost("announcements")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> PublishAnnouncement([FromBody] PublishAnnouncementRequest request, CancellationToken ct)
    {
        var result = await _inbox.PublishAnnouncementAsync(request, ct);
        return result.Success ? Ok() : BadRequest(new { error = result.Error });
    }

    // ---- Push device tokens ----

    [HttpPost("devices")]
    public async Task<IActionResult> RegisterDevice([FromBody] RegisterDeviceRequest request, CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var result = await _devices.RegisterAsync(userId.Value, request, ct);
        return result.Success ? Ok(new { deviceId = result.DeviceId }) : BadRequest(new { error = result.Error });
    }

    [HttpDelete("devices")]
    public async Task<IActionResult> DeregisterDevice([FromQuery] string token, CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var result = await _devices.DeregisterAsync(userId.Value, token, ct);
        return result.Success ? Ok() : NotFound(new { error = result.Error });
    }

    [HttpGet("devices")]
    public async Task<IActionResult> ListDevices(CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _devices.ListForUserAsync(userId.Value, ct));
    }

    // ---- Preferences ----

    [HttpGet("preferences")]
    public async Task<IActionResult> GetPreferences(CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _preferences.GetAllAsync(userId.Value, ct));
    }

    [HttpPut("preferences")]
    public async Task<IActionResult> SetPreference([FromBody] SetPreferenceRequest request, CancellationToken ct)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var ok = await _preferences.SetAsync(userId.Value, request, ct);
        return ok ? Ok() : BadRequest(new { error = "Could not save preference." });
    }
}

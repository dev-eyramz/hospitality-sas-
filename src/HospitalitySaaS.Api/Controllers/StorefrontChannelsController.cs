using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Api.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/storefront/channels")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("storefront_online_ordering")]
[RequireModuleEntitlement("storefront_channel_sync")]
public sealed class StorefrontChannelsController : ControllerBase
{
    private readonly StorefrontChannelSyncService _service;

    public StorefrontChannelsController(StorefrontChannelSyncService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> GetChannels([FromQuery] Guid? venueId, CancellationToken ct) =>
        Ok(await _service.GetChannelsAsync(venueId, ct));

    [HttpPost("connections")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ConfigureConnection(
        [FromBody] ConfigureStorefrontChannelRequest request, CancellationToken ct)
    {
        var (connection, error) = await _service.ConfigureAsync(request, ct);
        return connection is null
            ? BadRequest(new { error })
            : Ok(connection);
    }

    [HttpDelete("connections/{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> Disconnect(Guid id, CancellationToken ct) =>
        await _service.DisconnectAsync(id, ct) ? NoContent() : NotFound();

    [HttpPost("connections/{id:guid}/webhook-secret")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> RotateWebhookSecret(Guid id, CancellationToken ct)
    {
        var (secret, error) = await _service.RotateWebhookSecretAsync(id, ct);
        if (secret is null) return NotFound(new { error });
        return Ok(new { webhookPath = $"/api/v1/webhooks/storefront-channels/{id}/orders", webhookSecret = secret });
    }

    [HttpGet("reviews")]
    public async Task<IActionResult> GetReviews([FromQuery] Guid? venueId, CancellationToken ct) =>
        Ok(await _service.GetReviewsAsync(venueId, ct));

    [HttpGet("inbound-orders")]
    public async Task<IActionResult> GetInboundOrders([FromQuery] Guid? venueId, CancellationToken ct) =>
        Ok(await _service.GetInboundOrdersAsync(venueId, ct));

    [HttpPost("inbound-orders/{id:guid}/retry")]
    public async Task<IActionResult> RetryInboundOrder(Guid id, CancellationToken ct) =>
        await _service.RetryInboundOrderAsync(id, ct)
            ? Accepted(new { status = "received" })
            : Conflict(new { error = "This channel order is not available for retry." });

    [HttpPost("reviews/{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
    {
        var (found, success, error) = await _service.ApproveAsync(id, ct);
        if (!found) return Conflict(new { error });
        if (!success) return Conflict(new { error });
        return Accepted(new { status = "queued" });
    }

    [HttpPost("reviews/{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, CancellationToken ct) =>
        await _service.RejectAsync(id, ct)
            ? Ok(new { status = "rejected" })
            : Conflict(new { error = "This change is no longer awaiting review." });

    [HttpPost("reviews/{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
    {
        var (found, success, error) = await _service.RetryAsync(id, ct);
        if (!found) return Conflict(new { error });
        if (!success) return Conflict(new { error });
        return Accepted(new { status = "queued" });
    }
}

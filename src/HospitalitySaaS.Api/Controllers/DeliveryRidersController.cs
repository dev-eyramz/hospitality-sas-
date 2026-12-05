using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Deliveries;
using HospitalitySaaS.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HospitalitySaaS.Api.Controllers;

public sealed class RegisterDeliveryRiderDto
{
    [Required, EmailAddress]
    public string Email { get; init; } = string.Empty;

    [Required, MinLength(10)]
    public string Password { get; init; } = string.Empty;

    [Required]
    public string FirstName { get; init; } = string.Empty;

    [Required]
    public string LastName { get; init; } = string.Empty;

    [Required]
    public string Phone { get; init; } = string.Empty;

    [Required, MinLength(1), MaxLength(20)]
    public IReadOnlyCollection<Guid> TenantIds { get; init; } = [];
}

public record LoginDeliveryRiderDto([param: Required, EmailAddress] string Email, [param: Required] string Password);
public record RiderClaimDeliveryDto(Guid TenantId);
public record RiderUpdateDeliveryStatusDto(Guid TenantId, string Status, string? DriverNotes);
public record RiderLocationUpdateDto(
    Guid TenantId,
    [param: Range(-90, 90)] decimal? Latitude,
    [param: Range(-180, 180)] decimal? Longitude);
public record TenantAssignRiderDto(Guid RiderId);
public record ReviewRiderLinkDto(bool Approve);

[ApiController]
[Route("api/v1/riders")]
public class DeliveryRidersController : ControllerBase
{
    private readonly DeliveryRiderService _service;

    public DeliveryRidersController(DeliveryRiderService service) => _service = service;

    [HttpGet("tenants")]
    [AllowAnonymous]
    public async Task<IActionResult> GetTenants(CancellationToken ct) =>
        Ok(await _service.GetActiveTenantsAsync(ct));

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Register([FromBody] RegisterDeliveryRiderDto dto, CancellationToken ct)
    {
        var result = await _service.RegisterAsync(
            dto.Email, dto.Password, dto.FirstName, dto.LastName, dto.Phone, dto.TenantIds, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return Ok(new { id = result.RiderId, token = result.Token, expiresAt = result.ExpiresAt });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] LoginDeliveryRiderDto dto, CancellationToken ct)
    {
        var result = await _service.LoginAsync(dto.Email, dto.Password, ct);
        if (!result.Success)
            return Unauthorized(new { error = result.Error });
        return Ok(new { id = result.RiderId, token = result.Token, expiresAt = result.ExpiresAt });
    }

    [HttpGet("dashboard")]
    [Authorize(Roles = "DeliveryRider")]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
    {
        if (!TryGetRiderId(out var riderId)) return Unauthorized();
        var dashboard = await _service.GetDashboardAsync(riderId, ct);
        return dashboard is null ? Unauthorized() : Ok(dashboard);
    }

    [HttpPost("deliveries/{deliveryId:guid}/claim")]
    [Authorize(Roles = "DeliveryRider")]
    public async Task<IActionResult> Claim(Guid deliveryId, [FromBody] RiderClaimDeliveryDto dto, CancellationToken ct)
    {
        if (!TryGetRiderId(out var riderId)) return Unauthorized();
        var result = await _service.ClaimDeliveryAsync(riderId, dto.TenantId, deliveryId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("deliveries/{deliveryId:guid}/status")]
    [Authorize(Roles = "DeliveryRider")]
    public async Task<IActionResult> UpdateStatus(
        Guid deliveryId,
        [FromBody] RiderUpdateDeliveryStatusDto dto,
        CancellationToken ct)
    {
        if (!TryGetRiderId(out var riderId)) return Unauthorized();
        if (!Enum.TryParse<DeliveryStatus>(dto.Status, true, out var status))
            return BadRequest(new { error = $"Unknown delivery status '{dto.Status}'." });
        var result = await _service.UpdateDeliveryStatusAsync(
            riderId, dto.TenantId, deliveryId, status, dto.DriverNotes, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("deliveries/{deliveryId:guid}/location")]
    [Authorize(Roles = "DeliveryRider")]
    public async Task<IActionResult> UpdateLocation(
        Guid deliveryId,
        [FromBody] RiderLocationUpdateDto dto,
        CancellationToken ct)
    {
        if (!TryGetRiderId(out var riderId)) return Unauthorized();
        if (dto.Latitude is not decimal latitude || dto.Longitude is not decimal longitude)
            return BadRequest(new { error = "Latitude and longitude are required." });
        var result = await _service.RecordLocationAsync(
            riderId, dto.TenantId, deliveryId, latitude, longitude, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("notifications/{notificationId:guid}/read")]
    [Authorize(Roles = "DeliveryRider")]
    public async Task<IActionResult> MarkNotificationRead(Guid notificationId, CancellationToken ct)
    {
        if (!TryGetRiderId(out var riderId)) return Unauthorized();
        return await _service.MarkNotificationReadAsync(riderId, notificationId, ct) ? Ok() : NotFound();
    }

    private bool TryGetRiderId(out Guid riderId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out riderId);
}

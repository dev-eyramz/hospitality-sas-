using HospitalitySaaS.Application.Kitchen;
using HospitalitySaaS.Application.Ordering;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record KitchenStationDto(Guid Id, string Name, int DisplayOrder);
public record CreateKitchenStationDto(Guid VenueId, string Name, int DisplayOrder);
public record UpdateKitchenStationDto(string? Name, int? DisplayOrder);
public record ReorderStationsDto(List<Guid> OrderedStationIds);

public record KitchenTicketLineDto(string MenuItemName, int Quantity, string? Notes);
public record KitchenTicketDto(
    Guid Id, Guid OrderId, int OrderNumber, string Status,
    DateTimeOffset FiredAt, int ElapsedSeconds, string AgeSeverity,
    List<KitchenTicketLineDto> Lines);

public record UpdateTicketStatusDto(KitchenTicketStatus NewStatus);
public record VoidTicketDto(string Reason);

[ApiController]
[Route("api/v1/kitchen")]
[RequireModuleEntitlement("kitchen_kds")]
public class KitchenController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly KitchenTicketService _ticketService;
    private readonly OrderService _orderService;

    public KitchenController(AppDbContext db, ITenantContext tenantContext, KitchenTicketService ticketService, OrderService orderService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _ticketService = ticketService;
        _orderService = orderService;
    }

    [HttpGet("stations")]
    public async Task<ActionResult<IEnumerable<KitchenStationDto>>> ListStations([FromQuery] Guid venueId, CancellationToken ct)
    {
        var stations = await _db.Set<KitchenStation>().AsNoTracking()
            .Where(s => s.VenueId == venueId && s.IsActive)
            .OrderBy(s => s.DisplayOrder)
            .Select(s => new KitchenStationDto(s.Id, s.Name, s.DisplayOrder))
            .ToListAsync(ct);

        return Ok(stations);
    }

    [HttpPost("stations")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateStation([FromBody] CreateKitchenStationDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        var station = new KitchenStation
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Name = dto.Name,
            DisplayOrder = dto.DisplayOrder
        };

        _db.Set<KitchenStation>().Add(station);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(ListStations), new { venueId = dto.VenueId }, new { id = station.Id });
    }

    [HttpGet("stations/{id:guid}")]
    public async Task<IActionResult> GetStation(Guid id, CancellationToken ct)
    {
        var station = await _db.Set<KitchenStation>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (station is null)
            return NotFound();

        return Ok(new KitchenStationDto(station.Id, station.Name, station.DisplayOrder));
    }

    [HttpPut("stations/{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateStation(Guid id, [FromBody] UpdateKitchenStationDto dto, CancellationToken ct)
    {
        var station = await _db.Set<KitchenStation>().FirstOrDefaultAsync(s => s.Id == id && s.IsActive, ct);
        if (station is null)
            return NotFound();

        if (dto.Name is not null) station.Name = dto.Name;
        if (dto.DisplayOrder is not null) station.DisplayOrder = dto.DisplayOrder.Value;

        await _db.SaveChangesAsync(ct);
        return Ok(new KitchenStationDto(station.Id, station.Name, station.DisplayOrder));
    }

    /// <summary>
    /// Soft-delete only. MenuItem.KitchenStationId and
    /// KitchenTicket.StationId both FK here — deactivating (not
    /// removing) keeps historical tickets and existing menu item
    /// routing intact rather than nulling them out or failing on the
    /// FK. A menu item still pointed at a now-inactive station simply
    /// stops appearing in ListStations/ListTickets' active queues;
    /// reassigning those items to a different station is a separate,
    /// deliberate menu-management action, not an automatic side effect
    /// of deleting the station.
    /// </summary>
    [HttpDelete("stations/{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> DeleteStation(Guid id, CancellationToken ct)
    {
        var rowsAffected = await _db.Set<KitchenStation>().Where(s => s.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.IsActive, false), ct);

        return rowsAffected == 0 ? NotFound() : Ok();
    }

    [HttpPut("stations/reorder")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ReorderStations([FromBody] ReorderStationsDto dto, CancellationToken ct)
    {
        var stations = await _db.Set<KitchenStation>()
            .Where(s => dto.OrderedStationIds.Contains(s.Id) && s.IsActive)
            .ToListAsync(ct);

        if (stations.Count != dto.OrderedStationIds.Count)
            return Conflict(new { error = "One or more station ids were not found or are not active." });

        for (var i = 0; i < dto.OrderedStationIds.Count; i++)
            stations.First(s => s.Id == dto.OrderedStationIds[i]).DisplayOrder = i;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// The screen a station actually watches during service. Pass
    /// stationId to see one station's queue, or omit it to see the
    /// "unrouted" ticket queue (station_id IS NULL — items with no
    /// station assigned). activeOnly (default true) excludes
    /// Bumped/Voided tickets, which is what a live KDS view wants;
    /// pass false for a historical/reporting view.
    /// </summary>
    [HttpGet("tickets")]
    public async Task<ActionResult<IEnumerable<KitchenTicketDto>>> ListTickets(
        [FromQuery] Guid? stationId, [FromQuery] Guid? venueId, [FromQuery] bool activeOnly, CancellationToken ct)
    {
        var query = _db.Set<KitchenTicket>().AsNoTracking()
            .Include(t => t.Order)
            .Include(t => t.LineItems).ThenInclude(l => l.OrderLineItem)
            .Where(t => t.StationId == stationId);

        if (venueId is not null)
            query = query.Where(t => t.VenueId == venueId);

        if (activeOnly)
            query = query.Where(t => t.Status != KitchenTicketStatus.Bumped && t.Status != KitchenTicketStatus.Voided);

        var tickets = await query.OrderBy(t => t.FiredAt).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;

        var result = tickets.Select(t =>
        {
            var elapsed = now - t.FiredAt;
            var severity = elapsed >= KitchenTicketService.LateAge ? "Late"
                : elapsed >= KitchenTicketService.WarningAge ? "Warning"
                : "OnTime";

            return new KitchenTicketDto(
                t.Id,
                t.OrderId,
                t.Order!.OrderNumber,
                t.Status.ToString(),
                t.FiredAt,
                (int)elapsed.TotalSeconds,
                severity,
                t.LineItems.Select(l => new KitchenTicketLineDto(
                    l.OrderLineItem!.MenuItemNameSnapshot, l.OrderLineItem.Quantity, l.OrderLineItem.Notes)).ToList());
        }).ToList();

        return Ok(result);
    }

    [HttpGet("tickets/{id:guid}")]
    public async Task<IActionResult> GetTicket(Guid id, CancellationToken ct)
    {
        var t = await _db.Set<KitchenTicket>().AsNoTracking()
            .Include(t => t.Order)
            .Include(t => t.LineItems).ThenInclude(l => l.OrderLineItem)
            .FirstOrDefaultAsync(t => t.Id == id, ct);

        if (t is null)
            return NotFound();

        var elapsed = DateTimeOffset.UtcNow - t.FiredAt;
        var severity = elapsed >= KitchenTicketService.LateAge ? "Late"
            : elapsed >= KitchenTicketService.WarningAge ? "Warning" : "OnTime";

        return Ok(new KitchenTicketDto(
            t.Id, t.OrderId, t.Order!.OrderNumber, t.Status.ToString(),
            t.FiredAt, (int)elapsed.TotalSeconds, severity,
            t.LineItems.Select(l => new KitchenTicketLineDto(
                l.OrderLineItem!.MenuItemNameSnapshot, l.OrderLineItem.Quantity, l.OrderLineItem.Notes)).ToList()));
    }

    /// <summary>
    /// Distinct from the normal status-transition endpoint above: a
    /// void is a manager pulling a ticket out of the kitchen workflow
    /// entirely (wrong item fired, order changed) rather than the
    /// kitchen progressing it, so it's reason-required and
    /// management-gated. Does NOT touch the parent order's status —
    /// voiding a kitchen ticket is a kitchen-floor correction; whether
    /// the order itself needs to change (e.g. a line item removed) is
    /// a separate OrderService decision this endpoint doesn't make for
    /// the caller.
    /// </summary>
    [HttpPost("tickets/{id:guid}/void")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> VoidTicket(Guid id, [FromBody] VoidTicketDto dto, CancellationToken ct)
    {
        var ticket = await _db.Set<KitchenTicket>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null)
            return NotFound();

        if (ticket.Status is KitchenTicketStatus.Bumped or KitchenTicketStatus.Voided)
            return Conflict(new { error = $"Cannot void a {ticket.Status} ticket." });

        ticket.Status = KitchenTicketStatus.Voided;
        ticket.VoidedAt = DateTimeOffset.UtcNow;
        ticket.VoidReason = dto.Reason;
        await _db.SaveChangesAsync(ct);

        return Ok();
    }

    /// <summary>
    /// The other half of the KitchenTicketService/OrderService
    /// orchestration — see KitchenTicketService's doc comment. Two
    /// separate auto-advances can fire off one ticket update: the
    /// first ticket starting work pushes the order from Confirmed to
    /// Preparing, and the last ticket reaching Ready pushes it to
    /// Ready. Both matter because OrderService's own state machine
    /// only allows Confirmed -> Preparing -> Ready, never
    /// Confirmed -> Ready directly.
    /// </summary>
    [HttpPost("tickets/{id:guid}/status")]
    public async Task<IActionResult> UpdateTicketStatus(Guid id, [FromBody] UpdateTicketStatusDto dto, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var orderId = await _db.Set<KitchenTicket>()
            .Where(ticket => ticket.Id == id)
            .Select(ticket => (Guid?)ticket.OrderId)
            .FirstOrDefaultAsync(ct);
        if (orderId is null)
        {
            await transaction.RollbackAsync(ct);
            return Conflict(new { error = "Ticket not found." });
        }

        var order = await _db.Set<Order>()
            .FromSqlInterpolated($"SELECT * FROM orders WHERE id = {orderId.Value} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            await transaction.RollbackAsync(ct);
            return Conflict(new { error = "Order not found for this ticket." });
        }

        var result = await _ticketService.UpdateTicketStatusAsync(id, dto.NewStatus, ct);
        if (!result.Success)
        {
            await transaction.RollbackAsync(ct);
            return Conflict(new { error = result.Error });
        }

        // The ticket change remains valid if the order has already advanced independently.
        if (result.ShouldAdvanceToPreparing && result.OrderId is not null)
            await _orderService.UpdateStatusAsync(result.OrderId.Value, OrderStatus.Preparing, ct);

        if (result.AllTicketsReadyForOrder && result.OrderId is not null)
            await _orderService.UpdateStatusAsync(result.OrderId.Value, OrderStatus.Ready, ct);

        await transaction.CommitAsync(ct);
        return Ok();
    }
}

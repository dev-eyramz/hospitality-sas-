using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Claims;
using HospitalitySaaS.Application.Deliveries;
using HospitalitySaaS.Application.Kitchen;
using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Application.Ordering;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record KitchenStationDto(
    Guid Id, string Name, int DisplayOrder, int WarningThresholdMinutes, int LateThresholdMinutes);
public record CreateKitchenStationDto(
    Guid VenueId, string Name, int DisplayOrder, int WarningThresholdMinutes, int LateThresholdMinutes);
public record UpdateKitchenStationDto(
    string? Name, int? DisplayOrder, int? WarningThresholdMinutes = null, int? LateThresholdMinutes = null);
public record KitchenVenueTimingSettingsDto(int WarningThresholdMinutes, int LateThresholdMinutes);
public record ReorderStationsDto(List<Guid> OrderedStationIds);

public record KitchenRecipeIngredientDto(
    Guid InventoryItemId, string Name, string? Unit, decimal RequiredQuantity,
    decimal? CurrentStock, decimal? UnitCost);
public record KitchenTicketLineDto(
    Guid MenuItemId, string MenuItemName, int Quantity, string? Notes,
    List<KitchenRecipeIngredientDto> RecipeIngredients);
public record KitchenTicketDto(
    Guid Id, Guid OrderId, int OrderNumber, string Status,
    string FulfillmentType, string OrderStatus, string? StationName, string? DeliveryStatus,
    DateTimeOffset FiredAt, int ElapsedSeconds, string AgeSeverity,
    List<KitchenTicketLineDto> Lines);

public record UpdateTicketStatusDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] KitchenTicketStatus NewStatus);
public record VoidTicketDto(string Reason);
public record KitchenProductionEntryDto(
    Guid Id, Guid VenueId, DateOnly ProductionDate, Guid MenuItemId, string MenuItemName,
    int PlannedQuantity, int CookedQuantity, int ReadyQuantity, int ServedQuantity,
    int LeftoverQuantity, DateTimeOffset? DueAt, string? Notes, DateTimeOffset UpdatedAt);
public record SaveKitchenProductionDto(
    Guid VenueId, DateOnly ProductionDate, Guid MenuItemId,
    int PlannedQuantity, int CookedQuantity, int ReadyQuantity, int ServedQuantity,
    int LeftoverQuantity, DateTimeOffset? DueAt, string? Notes);
public record KitchenManualTicketDto(
    Guid Id, Guid VenueId, Guid? StationId, string? StationName, Guid? MenuItemId,
    string Title, int Quantity, string? Instructions, string Status, DateTimeOffset? DueAt,
    DateTimeOffset CreatedAt, Guid? OrderId = null, int? OrderNumber = null);
public record CreateKitchenManualTicketDto(
    Guid VenueId, Guid? StationId, Guid? MenuItemId, string Title, int Quantity,
    string? Instructions, DateTimeOffset? DueAt);
public record UpdateKitchenManualTicketStatusDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] KitchenTicketStatus NewStatus,
    string? Reason);
public record KitchenTeamMessageDto(
    Guid Id, Guid VenueId, Guid? TicketId, Guid? OrderId, int? OrderNumber,
    Guid? ManualTicketId, string AuthorName, string Message, DateTimeOffset CreatedAt);
public record CreateKitchenTeamMessageDto(
    Guid VenueId, Guid? TicketId, Guid? OrderId, Guid? ManualTicketId, string Message);
public record KitchenInventoryAdjustmentDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] StockMovementType MovementType,
    decimal QuantityDelta, string Notes);

[ApiController]
[Route("api/v1/kitchen")]
[RequireModuleEntitlement("kitchen_kds")]
public class KitchenController : ControllerBase
{
    private sealed record RecipeIngredientSnapshot(Guid InventoryItemId, decimal QuantityRequired);
    private sealed record InventoryIngredientInfo(string Name, string Unit, decimal CurrentStock, decimal? UnitCost);

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly KitchenTicketService _ticketService;
    private readonly OrderService _orderService;
    private readonly DeliveryService _deliveryService;
    private readonly InventoryService _inventoryService;

    public KitchenController(
        AppDbContext db, ITenantContext tenantContext, KitchenTicketService ticketService,
        OrderService orderService, DeliveryService deliveryService, InventoryService inventoryService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _ticketService = ticketService;
        _orderService = orderService;
        _deliveryService = deliveryService;
        _inventoryService = inventoryService;
    }

    [HttpGet("venues/{venueId:guid}/timing-settings")]
    public async Task<IActionResult> GetVenueTimingSettings(Guid venueId, CancellationToken ct)
    {
        var settings = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == venueId && venue.TenantId == _tenantContext.TenantId)
            .Select(venue => new KitchenVenueTimingSettingsDto(
                venue.KitchenWarningThresholdMinutes, venue.KitchenLateThresholdMinutes))
            .FirstOrDefaultAsync(ct);
        return settings is null ? NotFound() : Ok(settings);
    }

    [HttpPut("venues/{venueId:guid}/timing-settings")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateVenueTimingSettings(
        Guid venueId, [FromBody] KitchenVenueTimingSettingsDto dto, CancellationToken ct)
    {
        if (!AreValidThresholds(dto.WarningThresholdMinutes, dto.LateThresholdMinutes))
            return BadRequest(new { error = "Warning threshold must be nonnegative and earlier than the late threshold." });

        var venue = await _db.Venues.FirstOrDefaultAsync(
            candidate => candidate.Id == venueId && candidate.TenantId == _tenantContext.TenantId, ct);
        if (venue is null)
            return NotFound();

        venue.KitchenWarningThresholdMinutes = dto.WarningThresholdMinutes;
        venue.KitchenLateThresholdMinutes = dto.LateThresholdMinutes;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpGet("stations")]
    public async Task<ActionResult<IEnumerable<KitchenStationDto>>> ListStations([FromQuery] Guid venueId, CancellationToken ct)
    {
        var stations = await _db.Set<KitchenStation>().AsNoTracking()
            .Where(s => s.VenueId == venueId && s.IsActive)
            .OrderBy(s => s.DisplayOrder)
            .Select(s => new KitchenStationDto(
                s.Id, s.Name, s.DisplayOrder, s.WarningThresholdMinutes, s.LateThresholdMinutes))
            .ToListAsync(ct);

        return Ok(stations);
    }

    [HttpPost("stations")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateStation([FromBody] CreateKitchenStationDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");
        if (!AreValidThresholds(dto.WarningThresholdMinutes, dto.LateThresholdMinutes))
            return BadRequest(new { error = "Warning threshold must be nonnegative and earlier than the late threshold." });

        var station = new KitchenStation
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Name = dto.Name,
            DisplayOrder = dto.DisplayOrder,
            WarningThresholdMinutes = dto.WarningThresholdMinutes,
            LateThresholdMinutes = dto.LateThresholdMinutes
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

        return Ok(new KitchenStationDto(
            station.Id, station.Name, station.DisplayOrder,
            station.WarningThresholdMinutes, station.LateThresholdMinutes));
    }

    [HttpPut("stations/{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateStation(Guid id, [FromBody] UpdateKitchenStationDto dto, CancellationToken ct)
    {
        var station = await _db.Set<KitchenStation>().FirstOrDefaultAsync(s => s.Id == id && s.IsActive, ct);
        if (station is null)
            return NotFound();

        var warningMinutes = dto.WarningThresholdMinutes ?? station.WarningThresholdMinutes;
        var lateMinutes = dto.LateThresholdMinutes ?? station.LateThresholdMinutes;
        if (!AreValidThresholds(warningMinutes, lateMinutes))
            return BadRequest(new { error = "Warning threshold must be nonnegative and earlier than the late threshold." });

        if (dto.Name is not null) station.Name = dto.Name;
        if (dto.DisplayOrder is not null) station.DisplayOrder = dto.DisplayOrder.Value;
        station.WarningThresholdMinutes = warningMinutes;
        station.LateThresholdMinutes = lateMinutes;

        await _db.SaveChangesAsync(ct);
        return Ok(new KitchenStationDto(
            station.Id, station.Name, station.DisplayOrder,
            station.WarningThresholdMinutes, station.LateThresholdMinutes));
    }

    private static bool AreValidThresholds(int warningMinutes, int lateMinutes) =>
        warningMinutes >= 0 && lateMinutes > warningMinutes && lateMinutes <= 1440;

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
    /// stationId to see one station's queue, unroutedOnly for items
    /// with no assigned station, or omit both to see all stations.
    /// activeOnly excludes Bumped/Voided tickets; date limits the
    /// result to a UTC calendar day for production planning.
    /// </summary>
    [HttpGet("tickets")]
    public async Task<ActionResult<IEnumerable<KitchenTicketDto>>> ListTickets(
        [FromQuery] Guid? stationId,
        [FromQuery] Guid? venueId,
        [FromQuery] bool activeOnly = true,
        [FromQuery] bool unroutedOnly = false,
        [FromQuery] DateOnly? date = null,
        CancellationToken ct = default)
    {
        if (stationId is not null && unroutedOnly)
            return BadRequest(new { error = "Choose either a station or unrouted tickets, not both." });

        var query = _db.Set<KitchenTicket>().AsNoTracking()
            .Include(t => t.Order)
            .Include(t => t.Station)
            .Include(t => t.LineItems).ThenInclude(l => l.OrderLineItem)
            .AsQueryable();

        if (stationId is not null)
            query = query.Where(t => t.StationId == stationId);
        else if (unroutedOnly)
            query = query.Where(t => t.StationId == null);

        if (venueId is not null)
            query = query.Where(t => t.VenueId == venueId);

        if (activeOnly)
            query = query.Where(t => t.Status != KitchenTicketStatus.Bumped && t.Status != KitchenTicketStatus.Voided);

        if (date is not null)
        {
            var fromUtc = new DateTimeOffset(date.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var untilUtc = fromUtc.AddDays(1);
            query = query.Where(t => t.FiredAt >= fromUtc && t.FiredAt < untilUtc);
        }

        var tickets = await query.OrderBy(t => t.FiredAt).ToListAsync(ct);
        return Ok(await MapTicketsAsync(tickets, ct));
    }

    [HttpGet("tickets/{id:guid}")]
    public async Task<IActionResult> GetTicket(Guid id, CancellationToken ct)
    {
        var t = await _db.Set<KitchenTicket>().AsNoTracking()
            .Include(t => t.Order)
            .Include(t => t.Station)
            .Include(t => t.LineItems).ThenInclude(l => l.OrderLineItem)
            .FirstOrDefaultAsync(t => t.Id == id, ct);

        if (t is null)
            return NotFound();

        var result = await MapTicketsAsync([t], ct);
        return Ok(result[0]);
    }

    private async Task<List<KitchenTicketDto>> MapTicketsAsync(
        IReadOnlyCollection<KitchenTicket> tickets, CancellationToken ct)
    {
        var orderLines = tickets
            .SelectMany(ticket => ticket.LineItems)
            .Where(ticketLine => !ticketLine.IsVoided
                && ticketLine.OrderLineItem is { IsVoided: false })
            .Select(ticketLine => ticketLine.OrderLineItem!)
            .DistinctBy(line => line.Id)
            .ToList();

        var recipesByLineId = new Dictionary<Guid, List<RecipeIngredientSnapshot>>();
        foreach (var line in orderLines.Where(line => line.RecipeSnapshot is not null))
        {
            recipesByLineId[line.Id] = JsonSerializer.Deserialize<List<RecipeIngredientSnapshot>>(line.RecipeSnapshot!)
                ?? throw new JsonException($"Recipe snapshot for order line {line.Id} is empty.");
        }

        var legacyMenuItemIds = orderLines
            .Where(line => line.RecipeSnapshot is null)
            .Select(line => line.MenuItemId)
            .Distinct()
            .ToList();
        if (legacyMenuItemIds.Count > 0)
        {
            var legacyRecipes = await _db.Set<MenuItemIngredient>().AsNoTracking()
                .Where(ingredient => legacyMenuItemIds.Contains(ingredient.MenuItemId))
                .Select(ingredient => new
                {
                    ingredient.MenuItemId,
                    ingredient.InventoryItemId,
                    ingredient.QuantityRequired
                })
                .ToListAsync(ct);

            foreach (var line in orderLines.Where(line => line.RecipeSnapshot is null))
            {
                recipesByLineId[line.Id] = legacyRecipes
                    .Where(ingredient => ingredient.MenuItemId == line.MenuItemId)
                    .Select(ingredient => new RecipeIngredientSnapshot(
                        ingredient.InventoryItemId, ingredient.QuantityRequired))
                    .ToList();
            }
        }

        var inventoryIds = recipesByLineId.Values
            .SelectMany(recipe => recipe)
            .Select(ingredient => ingredient.InventoryItemId)
            .Distinct()
            .ToList();
        var inventoryById = await _db.Set<InventoryItem>().AsNoTracking()
            .Where(item => inventoryIds.Contains(item.Id))
            .ToDictionaryAsync(
                item => item.Id,
                item => new InventoryIngredientInfo(
                    item.Name, item.Unit.ToString(), item.CurrentQuantity, item.UnitCost),
                ct);

        var orderIds = tickets.Select(ticket => ticket.OrderId).Distinct().ToList();
        var deliveryStatusByOrderId = await _db.Deliveries.AsNoTracking()
            .Where(delivery => orderIds.Contains(delivery.OrderId))
            .ToDictionaryAsync(delivery => delivery.OrderId, delivery => delivery.Status.ToString(), ct);
        var venueIds = tickets.Select(ticket => ticket.VenueId).Distinct().ToList();
        var venueTimingSettingsById = await _db.Venues.AsNoTracking()
            .Where(venue => venueIds.Contains(venue.Id))
            .ToDictionaryAsync(
                venue => venue.Id,
                venue => new KitchenVenueTimingSettingsDto(
                    venue.KitchenWarningThresholdMinutes, venue.KitchenLateThresholdMinutes),
                ct);

        var now = DateTimeOffset.UtcNow;
        return tickets.Select(ticket =>
        {
            var elapsed = now - ticket.FiredAt;
            if (!venueTimingSettingsById.TryGetValue(ticket.VenueId, out var venueTimingSettings))
                throw new InvalidOperationException($"Kitchen ticket {ticket.Id} references a missing venue.");
            var severity = KitchenTicketService.GetAgeSeverity(
                elapsed,
                ticket.Station?.WarningThresholdMinutes ?? venueTimingSettings.WarningThresholdMinutes,
                ticket.Station?.LateThresholdMinutes ?? venueTimingSettings.LateThresholdMinutes);

            var lines = ticket.LineItems
                .Where(ticketLine => !ticketLine.IsVoided
                    && ticketLine.OrderLineItem is { IsVoided: false })
                .Select(ticketLine =>
                {
                    var line = ticketLine.OrderLineItem!;
                    var recipe = recipesByLineId.GetValueOrDefault(line.Id) ?? [];
                    var ingredients = recipe.Select(ingredient =>
                    {
                        var inventory = inventoryById.GetValueOrDefault(ingredient.InventoryItemId);
                        return new KitchenRecipeIngredientDto(
                            ingredient.InventoryItemId,
                            inventory?.Name ?? "Inventory item unavailable",
                            inventory?.Unit,
                            ingredient.QuantityRequired * line.Quantity,
                            inventory?.CurrentStock,
                            inventory?.UnitCost);
                    }).ToList();

                    return new KitchenTicketLineDto(
                        line.MenuItemId,
                        line.MenuItemNameSnapshot,
                        line.Quantity,
                        line.Notes,
                        ingredients);
                })
                .ToList();

            return new KitchenTicketDto(
                ticket.Id,
                ticket.OrderId,
                ticket.Order!.OrderNumber,
                ticket.Status.ToString(),
                ticket.Order.FulfillmentType.ToString(),
                ticket.Order.Status.ToString(),
                ticket.Station?.Name,
                deliveryStatusByOrderId.GetValueOrDefault(ticket.OrderId),
                ticket.FiredAt,
                (int)elapsed.TotalSeconds,
                severity,
                lines);
        }).ToList();
    }

    [HttpGet("production")]
    public async Task<IActionResult> ListProduction(
        [FromQuery] Guid venueId, [FromQuery] DateOnly date, CancellationToken ct)
    {
        var entries = await _db.KitchenProductionEntries.AsNoTracking()
            .Where(entry => entry.VenueId == venueId && entry.ProductionDate == date)
            .OrderBy(entry => entry.MenuItem!.Name)
            .Select(entry => new KitchenProductionEntryDto(
                entry.Id, entry.VenueId, entry.ProductionDate, entry.MenuItemId, entry.MenuItem!.Name,
                entry.PlannedQuantity, entry.CookedQuantity, entry.ReadyQuantity, entry.ServedQuantity,
                entry.LeftoverQuantity, entry.DueAt, entry.Notes, entry.UpdatedAt))
            .ToListAsync(ct);

        return Ok(entries);
    }

    [HttpPut("production")]
    public async Task<IActionResult> SaveProduction(
        [FromBody] SaveKitchenProductionDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest(new { error = "No tenant resolved for this request." });
        if (dto.PlannedQuantity < 0 || dto.CookedQuantity < 0 || dto.ReadyQuantity < 0
            || dto.ServedQuantity < 0 || dto.LeftoverQuantity < 0)
            return BadRequest(new { error = "Production quantities cannot be negative." });
        if (dto.ReadyQuantity + dto.ServedQuantity + dto.LeftoverQuantity > dto.CookedQuantity)
            return BadRequest(new { error = "Ready, served, and leftover quantities cannot exceed the cooked quantity." });
        if (dto.Notes?.Length > 2000)
            return BadRequest(new { error = "Production notes cannot exceed 2,000 characters." });

        var menuItem = await _db.MenuItems.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == dto.MenuItemId && item.VenueId == dto.VenueId && item.IsActive, ct);
        if (menuItem is null)
            return BadRequest(new { error = "Choose an active menu item from this venue." });

        var entry = await _db.KitchenProductionEntries.FirstOrDefaultAsync(
            item => item.VenueId == dto.VenueId && item.ProductionDate == dto.ProductionDate
                && item.MenuItemId == dto.MenuItemId, ct);
        var userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedUserId)
            ? parsedUserId
            : (Guid?)null;

        if (entry is null)
        {
            entry = new KitchenProductionEntry
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.TenantId.Value,
                VenueId = dto.VenueId,
                ProductionDate = dto.ProductionDate,
                MenuItemId = dto.MenuItemId
            };
            _db.KitchenProductionEntries.Add(entry);
        }

        entry.PlannedQuantity = dto.PlannedQuantity;
        entry.CookedQuantity = dto.CookedQuantity;
        entry.ReadyQuantity = dto.ReadyQuantity;
        entry.ServedQuantity = dto.ServedQuantity;
        entry.LeftoverQuantity = dto.LeftoverQuantity;
        entry.DueAt = dto.DueAt;
        entry.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
        entry.UpdatedByUserId = userId;
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(new KitchenProductionEntryDto(
            entry.Id, entry.VenueId, entry.ProductionDate, entry.MenuItemId, menuItem.Name,
            entry.PlannedQuantity, entry.CookedQuantity, entry.ReadyQuantity, entry.ServedQuantity,
            entry.LeftoverQuantity, entry.DueAt, entry.Notes, entry.UpdatedAt));
    }

    [HttpGet("manual-tickets")]
    public async Task<IActionResult> ListManualTickets(
        [FromQuery] Guid venueId, [FromQuery] bool activeOnly = true, CancellationToken ct = default)
    {
        var query = _db.KitchenManualTickets.AsNoTracking()
            .Include(ticket => ticket.Station)
            .AsQueryable();
        query = query.Where(ticket => ticket.VenueId == venueId);
        if (activeOnly)
            query = query.Where(ticket => ticket.Status != KitchenTicketStatus.Bumped
                && ticket.Status != KitchenTicketStatus.Voided);

        var tickets = await query.OrderBy(ticket => ticket.DueAt ?? ticket.CreatedAt)
            .Select(ticket => new KitchenManualTicketDto(
                ticket.Id, ticket.VenueId, ticket.StationId, ticket.Station!.Name,
                ticket.MenuItemId, ticket.Title, ticket.Quantity, ticket.Instructions,
                ticket.Status.ToString(), ticket.DueAt, ticket.CreatedAt))
            .ToListAsync(ct);
        return Ok(tickets);
    }

    [HttpPost("manual-tickets")]
    public async Task<IActionResult> CreateManualTicket(
        [FromBody] CreateKitchenManualTicketDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest(new { error = "No tenant resolved for this request." });
        var title = string.IsNullOrWhiteSpace(dto.Title) ? string.Empty : dto.Title.Trim();
        if (title.Length is 0 or > 200 || dto.Quantity <= 0 || dto.Quantity > 10000)
            return BadRequest(new { error = "Enter a ticket title (up to 200 characters) and a quantity from 1 to 10,000." });
        if (dto.Instructions?.Length > 2000)
            return BadRequest(new { error = "Instructions cannot exceed 2,000 characters." });
        if (!await _db.Venues.AnyAsync(venue => venue.Id == dto.VenueId, ct))
            return BadRequest(new { error = "Venue not found." });
        if (dto.StationId is not null && !await _db.KitchenStations.AnyAsync(
                station => station.Id == dto.StationId && station.VenueId == dto.VenueId && station.IsActive, ct))
            return BadRequest(new { error = "Choose an active kitchen station from this venue." });
        if (dto.MenuItemId is not null && !await _db.MenuItems.AnyAsync(
                item => item.Id == dto.MenuItemId && item.VenueId == dto.VenueId && item.IsActive, ct))
            return BadRequest(new { error = "Choose an active menu item from this venue." });

        var ticket = new KitchenManualTicket
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            StationId = dto.StationId,
            MenuItemId = dto.MenuItemId,
            Title = title,
            Quantity = dto.Quantity,
            Instructions = string.IsNullOrWhiteSpace(dto.Instructions) ? null : dto.Instructions.Trim(),
            DueAt = dto.DueAt,
            CreatedByUserId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                ? userId
                : null,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.KitchenManualTickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(ListManualTickets), new { venueId = ticket.VenueId }, new { id = ticket.Id });
    }

    [HttpPost("manual-tickets/{id:guid}/status")]
    public async Task<IActionResult> UpdateManualTicketStatus(
        Guid id, [FromBody] UpdateKitchenManualTicketStatusDto dto, CancellationToken ct)
    {
        var ticket = await _db.KitchenManualTickets.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (ticket is null)
            return NotFound();
        if (dto.NewStatus == KitchenTicketStatus.Voided)
        {
            if (string.IsNullOrWhiteSpace(dto.Reason) || dto.Reason.Trim().Length > 500)
                return BadRequest(new { error = "A void reason is required and must be 500 characters or fewer." });
        }
        else if (dto.NewStatus is KitchenTicketStatus.New or KitchenTicketStatus.Voided)
            return BadRequest(new { error = "Manual tickets can progress to InProgress, Ready, or Bumped." });

        var valid = (ticket.Status, dto.NewStatus) switch
        {
            (KitchenTicketStatus.New, KitchenTicketStatus.InProgress) => true,
            (KitchenTicketStatus.InProgress, KitchenTicketStatus.Ready) => true,
            (KitchenTicketStatus.Ready, KitchenTicketStatus.Bumped) => true,
            (KitchenTicketStatus.New or KitchenTicketStatus.InProgress or KitchenTicketStatus.Ready,
                KitchenTicketStatus.Voided) => true,
            _ => false
        };
        if (!valid)
            return Conflict(new { error = $"Cannot transition a manual ticket from {ticket.Status} to {dto.NewStatus}." });

        ticket.Status = dto.NewStatus;
        var now = DateTimeOffset.UtcNow;
        switch (dto.NewStatus)
        {
            case KitchenTicketStatus.InProgress: ticket.StartedAt = now; break;
            case KitchenTicketStatus.Ready: ticket.ReadyAt = now; break;
            case KitchenTicketStatus.Bumped: ticket.BumpedAt = now; break;
            case KitchenTicketStatus.Voided:
                ticket.VoidedAt = now;
                ticket.VoidReason = dto.Reason!.Trim();
                break;
        }
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpGet("team-messages")]
    public async Task<IActionResult> ListTeamMessages(
        [FromQuery] Guid venueId, [FromQuery] Guid? ticketId, [FromQuery] Guid? orderId,
        [FromQuery] Guid? manualTicketId, CancellationToken ct)
    {
        var query = _db.KitchenTeamMessages.AsNoTracking()
            .Where(message => message.VenueId == venueId);
        if (ticketId is not null)
            query = query.Where(message => message.TicketId == ticketId);
        if (orderId is not null)
            query = query.Where(message => message.OrderId == orderId);
        if (manualTicketId is not null)
            query = query.Where(message => message.ManualTicketId == manualTicketId);

        var messages = await query.OrderByDescending(message => message.CreatedAt).Take(100)
            .Select(message => new KitchenTeamMessageDto(
                message.Id, message.VenueId, message.TicketId, message.OrderId,
                message.Order == null ? null : message.Order.OrderNumber,
                message.ManualTicketId, message.AuthorName, message.Message, message.CreatedAt))
            .ToListAsync(ct);
        return Ok(messages);
    }

    [HttpPost("team-messages")]
    public async Task<IActionResult> CreateTeamMessage(
        [FromBody] CreateKitchenTeamMessageDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest(new { error = "No tenant resolved for this request." });
        var messageText = string.IsNullOrWhiteSpace(dto.Message) ? string.Empty : dto.Message.Trim();
        if (messageText.Length is 0 or > 2000)
            return BadRequest(new { error = "Enter a message up to 2,000 characters." });
        if (new[] { dto.TicketId, dto.OrderId, dto.ManualTicketId }.Count(id => id is not null) > 1)
            return BadRequest(new { error = "Link a message to one order, kitchen ticket, or manual prep ticket." });

        KitchenTicket? linkedTicket = null;
        Order? linkedOrder = null;
        if (dto.TicketId is not null)
        {
            linkedTicket = await _db.KitchenTickets.AsNoTracking()
                .FirstOrDefaultAsync(ticket => ticket.Id == dto.TicketId && ticket.VenueId == dto.VenueId, ct);
            if (linkedTicket is null)
                return BadRequest(new { error = "Kitchen ticket not found for this venue." });
        }
        if (dto.OrderId is not null)
        {
            linkedOrder = await _db.Orders.AsNoTracking()
                .FirstOrDefaultAsync(order => order.Id == dto.OrderId && order.VenueId == dto.VenueId, ct);
            if (linkedOrder is null)
                return BadRequest(new { error = "Order not found for this venue." });
        }
        if (linkedTicket is not null && linkedOrder is not null && linkedTicket.OrderId != linkedOrder.Id)
            return BadRequest(new { error = "The selected kitchen ticket does not belong to the selected order." });
        if (dto.ManualTicketId is not null && !await _db.KitchenManualTickets.AnyAsync(
                ticket => ticket.Id == dto.ManualTicketId && ticket.VenueId == dto.VenueId, ct))
            return BadRequest(new { error = "Manual ticket not found for this venue." });

        var authorUserId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            ? userId
            : (Guid?)null;
        var user = authorUserId is null
            ? null
            : await _db.UserAccounts.AsNoTracking().Include(account => account.StaffMember)
                .FirstOrDefaultAsync(account => account.Id == authorUserId, ct);
        var staffName = user?.StaffMember is { } staff
            ? $"{staff.FirstName} {staff.LastName}".Trim()
            : null;
        var authorName = string.IsNullOrWhiteSpace(staffName) ? user?.Email : staffName;
        if (string.IsNullOrWhiteSpace(authorName))
            return Unauthorized(new { error = "Could not identify the message author." });

        var message = new KitchenTeamMessage
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            TicketId = linkedTicket?.Id,
            OrderId = linkedOrder?.Id ?? linkedTicket?.OrderId,
            ManualTicketId = dto.ManualTicketId,
            AuthorUserId = authorUserId,
            AuthorName = authorName,
            Message = messageText,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.KitchenTeamMessages.Add(message);
        await _db.SaveChangesAsync(ct);
        return Ok(new KitchenTeamMessageDto(
            message.Id, message.VenueId, message.TicketId, message.OrderId,
            linkedOrder?.OrderNumber, message.ManualTicketId, message.AuthorName, message.Message, message.CreatedAt));
    }

    [HttpPost("inventory/{inventoryItemId:guid}/adjust")]
    [RequireModuleEntitlement("inventory_stock")]
    public async Task<IActionResult> AdjustKitchenInventory(
        Guid inventoryItemId, [FromBody] KitchenInventoryAdjustmentDto dto, CancellationToken ct)
    {
        if (dto.MovementType is not (StockMovementType.Wasted or StockMovementType.Adjusted))
            return BadRequest(new { error = "Kitchen staff can record waste or a stock-count adjustment only." });
        if (dto.QuantityDelta == 0 || string.IsNullOrWhiteSpace(dto.Notes) || dto.Notes.Trim().Length > 500)
            return BadRequest(new { error = "Enter a nonzero quantity change and a reason up to 500 characters." });
        if (dto.MovementType == StockMovementType.Wasted && dto.QuantityDelta >= 0)
            return BadRequest(new { error = "Waste quantity must be negative to reduce stock." });

        var item = await _db.InventoryItems.AsNoTracking()
            .FirstOrDefaultAsync(inventoryItem => inventoryItem.Id == inventoryItemId && inventoryItem.IsActive, ct);
        if (item is null)
            return NotFound(new { error = "Active inventory item not found." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var result = await _inventoryService.AdjustAsync(
            inventoryItemId, dto.MovementType, dto.QuantityDelta, $"Kitchen: {dto.Notes.Trim()}", ct);
        if (!result.Success)
        {
            await transaction.RollbackAsync(ct);
            return Conflict(new { error = result.Error });
        }
        await transaction.CommitAsync(ct);
        return Ok();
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

        if (result.ShouldAdvanceToPreparing && order.Status == OrderStatus.Confirmed
            && result.OrderId is not null)
        {
            var orderUpdate = await _orderService.UpdateStatusAsync(result.OrderId.Value, OrderStatus.Preparing, ct);
            if (!orderUpdate.Success)
            {
                await transaction.RollbackAsync(ct);
                return Conflict(new { error = $"Ticket update failed to advance its order: {orderUpdate.Error}" });
            }
        }

        if (result.AllTicketsReadyForOrder && order.Status == OrderStatus.Preparing
            && result.OrderId is not null)
        {
            var orderUpdate = await _orderService.UpdateStatusAsync(result.OrderId.Value, OrderStatus.Ready, ct);
            if (!orderUpdate.Success)
            {
                await transaction.RollbackAsync(ct);
                return Conflict(new { error = $"Ready ticket update failed to advance its order: {orderUpdate.Error}" });
            }

            if (order.FulfillmentType == FulfillmentType.Delivery
                && !await _db.Deliveries.AnyAsync(delivery => delivery.OrderId == order.Id, ct))
            {
                var deliveryResult = await _deliveryService.CreateAsync(
                    new CreateDeliveryRequest(
                        order.Id,
                        order.VenueId,
                        DeliveryService.FormatDeliveryAddress(order),
                        order.DeliveryLatitude,
                        order.DeliveryLongitude),
                    ct);
                if (!deliveryResult.Success)
                {
                    await transaction.RollbackAsync(ct);
                    return Conflict(new { error = $"Order is ready, but its delivery could not be queued: {deliveryResult.Error}" });
                }
            }
        }

        await transaction.CommitAsync(ct);
        return Ok();
    }
}

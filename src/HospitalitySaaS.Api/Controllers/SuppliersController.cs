using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Suppliers;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateSupplierDto(string Name, string? ContactName, string? Email, string? Phone, string? Address, string? Notes);

public record CreatePurchaseOrderDto(
    Guid VenueId, Guid SupplierId, DateTimeOffset ExpectedDeliveryDate, string? Notes,
    List<PurchaseOrderLineDto> Lines);
public record PurchaseOrderLineDto(Guid InventoryItemId, decimal QuantityOrdered, decimal UnitCost);

[ApiController]
[Route("api/v1/suppliers")]
[RequireModuleEntitlement("procurement_suppliers")]
public class SuppliersController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly SupplierService _service;

    public SuppliersController(AppDbContext db, ITenantContext tenantContext, SupplierService service)
    {
        _db = db;
        _tenantContext = tenantContext;
        _service = service;
    }

    // ─── Suppliers ──────────────────────────────────────────────────

    [HttpGet]
    public async Task<IActionResult> ListSuppliers([FromQuery] bool activeOnly = true, [FromQuery] PageRequest? page = null, CancellationToken ct = default)
    {
        page ??= new PageRequest();
        var query = _db.Suppliers.AsNoTracking().AsQueryable();
        if (activeOnly)
            query = query.Where(s => s.IsActive);

        var result = await query
            .OrderBy(s => s.Name)
            .Select(s => new
            {
                s.Id, s.Name, s.ContactName, s.Email, s.Phone, s.Address, s.Notes, s.IsActive
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetSupplier(Guid id, CancellationToken ct)
    {
        var supplier = await _db.Suppliers.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id, ct);
        if (supplier is null) return NotFound();

        return Ok(new
        {
            supplier.Id, supplier.Name, supplier.ContactName, supplier.Email,
            supplier.Phone, supplier.Address, supplier.Notes, supplier.IsActive, supplier.CreatedAt
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateSupplier([FromBody] CreateSupplierDto dto, CancellationToken ct)
    {
        var result = await _service.CreateSupplierAsync(
            new CreateSupplierRequest(dto.Name, dto.ContactName, dto.Email, dto.Phone, dto.Address, dto.Notes), ct);
        return result.Success ? Ok(new { id = result.Id }) : Conflict(new { error = result.Error });
    }

    // ─── Purchase Orders ────────────────────────────────────────────

    [HttpGet("purchase-orders")]
    public async Task<IActionResult> ListPurchaseOrders(
        [FromQuery] Guid? venueId, [FromQuery] Guid? supplierId,
        [FromQuery] string? status, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.PurchaseOrders.AsNoTracking()
            .Include(p => p.Supplier)
            .AsQueryable();

        if (venueId is not null)
            query = query.Where(p => p.VenueId == venueId);
        if (supplierId is not null)
            query = query.Where(p => p.SupplierId == supplierId);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PurchaseOrderStatus>(status, true, out var parsedStatus))
            query = query.Where(p => p.Status == parsedStatus);

        var result = await query
            .OrderByDescending(p => p.CreatedAt)
            .Select(p => new
            {
                p.Id, p.VenueId, p.SupplierId,
                SupplierName = p.Supplier!.Name,
                Status = p.Status.ToString(),
                p.TotalCost, p.ExpectedDeliveryDate, p.ReceivedAt, p.CreatedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("purchase-orders/{id:guid}")]
    public async Task<IActionResult> GetPurchaseOrder(Guid id, CancellationToken ct)
    {
        var po = await _db.PurchaseOrders.AsNoTracking()
            .Include(p => p.Supplier)
            .Include(p => p.Lines).ThenInclude(l => l.InventoryItem)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (po is null) return NotFound();

        return Ok(new
        {
            po.Id, po.VenueId, po.SupplierId,
            SupplierName = po.Supplier!.Name,
            Status = po.Status.ToString(),
            po.TotalCost, po.Notes, po.ExpectedDeliveryDate,
            po.ReceivedAt, po.CreatedAt,
            Lines = po.Lines.Select(l => new
            {
                l.Id, l.InventoryItemId,
                ItemName = l.InventoryItem!.Name,
                l.QuantityOrdered, l.QuantityReceived, l.UnitCost, l.LineTotal
            })
        });
    }

    [HttpPost("purchase-orders")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreatePurchaseOrder([FromBody] CreatePurchaseOrderDto dto, CancellationToken ct)
    {
        var result = await _service.CreatePurchaseOrderAsync(
            new CreatePurchaseOrderRequest(dto.VenueId, dto.SupplierId, dto.ExpectedDeliveryDate, dto.Notes,
                dto.Lines.Select(l => new PurchaseOrderLineRequest(l.InventoryItemId, l.QuantityOrdered, l.UnitCost)).ToList()), ct);
        return result.Success ? Ok(new { id = result.Id }) : Conflict(new { error = result.Error });
    }

    [HttpPost("purchase-orders/{id:guid}/receive")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ReceivePurchaseOrder(Guid id, CancellationToken ct)
    {
        var result = await _service.ReceivePurchaseOrderAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Draft -> Submitted. Added alongside InventoryService's
    /// auto-reorder feature, which generates Draft purchase orders —
    /// this codebase had Create/Receive/Cancel for purchase orders but
    /// no way at all to move one to Submitted before this.
    /// </summary>
    [HttpPost("purchase-orders/{id:guid}/submit")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> SubmitPurchaseOrder(Guid id, CancellationToken ct)
    {
        var rowsAffected = await _db.PurchaseOrders
            .Where(p => p.Id == id && p.Status == PurchaseOrderStatus.Draft)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PurchaseOrderStatus.Submitted), ct);

        if (rowsAffected > 0)
            return Ok();

        var exists = await _db.PurchaseOrders.AsNoTracking().AnyAsync(p => p.Id == id, ct);
        return exists
            ? Conflict(new { error = "Only a Draft purchase order can be submitted." })
            : NotFound();
    }

    [HttpPost("purchase-orders/{id:guid}/cancel")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CancelPurchaseOrder(Guid id, CancellationToken ct)
    {
        var result = await _service.CancelPurchaseOrderAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    /// <summary>Closes "Par levels / auto-reorder" — see InventoryService.GenerateAutoReorderAsync's doc comment.</summary>
    [HttpPost("~/api/v1/inventory/auto-reorder")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> AutoReorder([FromQuery] Guid venueId, [FromServices] Application.Inventory.InventoryService inventoryService, CancellationToken ct)
    {
        var result = await inventoryService.GenerateAutoReorderAsync(venueId, ct);
        return Ok(result);
    }
}

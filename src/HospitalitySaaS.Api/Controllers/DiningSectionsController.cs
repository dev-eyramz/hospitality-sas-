using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record DiningSectionDto(Guid Id, Guid VenueId, string Name);
public record CreateDiningSectionDto(Guid VenueId, string Name);
public record UpdateDiningSectionDto(string Name);
public record AssignServerSectionDto(Guid StaffMemberId, DateOnly AssignedDate);
public record ServerSectionAssignmentDto(Guid Id, Guid DiningSectionId, string SectionName, Guid StaffMemberId, string StaffName, DateOnly AssignedDate);

/// <summary>Closes "Floor plan sections / zones" and "Server sections."</summary>
[ApiController]
[Route("api/v1/dining-tables/sections")]
[RequireModuleEntitlement("tables_reservations")]
public class DiningSectionsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public DiningSectionsController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, CancellationToken ct)
    {
        var sections = await _db.Set<DiningSection>().AsNoTracking()
            .Where(s => s.VenueId == venueId)
            .OrderBy(s => s.Name)
            .Select(s => new DiningSectionDto(s.Id, s.VenueId, s.Name))
            .ToListAsync(ct);

        return Ok(sections);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateDiningSectionDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        var nameTaken = await _db.Set<DiningSection>().AsNoTracking()
            .AnyAsync(s => s.VenueId == dto.VenueId && s.Name == dto.Name, ct);
        if (nameTaken)
            return Conflict(new { error = "A section with this name already exists for this venue." });

        var section = new DiningSection
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Name = dto.Name,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<DiningSection>().Add(section);
        await _db.SaveChangesAsync(ct);

        return Ok(new { id = section.Id });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateDiningSectionDto dto, CancellationToken ct)
    {
        var section = await _db.Set<DiningSection>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (section is null)
            return NotFound();

        section.Name = dto.Name;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>Member tables lose their SectionId (SET NULL), not deleted.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var section = await _db.Set<DiningSection>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (section is null)
            return NotFound();

        _db.Set<DiningSection>().Remove(section);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Closes "Server sections (which server covers which tables)" —
    /// scoped to one calendar date, not a recurring schedule (coverage
    /// genuinely changes daily). Assigning again for the same
    /// section+date REPLACES the prior assignment (matches the unique
    /// index in 049_..._and_promotions.sql — "who's covering it right
    /// now," not a history of every reassignment).
    /// </summary>
    [HttpPost("{id:guid}/assignments")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> AssignServer(Guid id, [FromBody] AssignServerSectionDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        var sectionExists = await _db.Set<DiningSection>().AsNoTracking().AnyAsync(s => s.Id == id, ct);
        if (!sectionExists)
            return NotFound();

        var existing = await _db.Set<ServerSectionAssignment>()
            .FirstOrDefaultAsync(a => a.DiningSectionId == id && a.AssignedDate == dto.AssignedDate, ct);

        if (existing is not null)
        {
            existing.StaffMemberId = dto.StaffMemberId;
        }
        else
        {
            _db.Set<ServerSectionAssignment>().Add(new ServerSectionAssignment
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.TenantId.Value,
                DiningSectionId = id,
                StaffMemberId = dto.StaffMemberId,
                AssignedDate = dto.AssignedDate,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpGet("assignments")]
    public async Task<IActionResult> ListAssignments([FromQuery] Guid venueId, [FromQuery] DateOnly date, CancellationToken ct)
    {
        var assignments = await _db.Set<ServerSectionAssignment>().AsNoTracking()
            .Where(a => a.AssignedDate == date)
            .Join(_db.Set<DiningSection>().Where(s => s.VenueId == venueId), a => a.DiningSectionId, s => s.Id, (a, s) => new { a, s })
            .Join(_db.Set<StaffMember>(), x => x.a.StaffMemberId, staff => staff.Id, (x, staff) => new ServerSectionAssignmentDto(
                x.a.Id, x.s.Id, x.s.Name, staff.Id, staff.FirstName + " " + staff.LastName, x.a.AssignedDate))
            .ToListAsync(ct);

        return Ok(assignments);
    }
}

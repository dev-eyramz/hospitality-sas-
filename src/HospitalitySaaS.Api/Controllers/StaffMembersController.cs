using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Application.Staff;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record StaffMemberDto(
    Guid Id, string FirstName, string LastName, string? Email,
    string EmploymentStatus, string EmploymentType, DateOnly? HireDate, string? PositionTitle,
    IReadOnlyList<OperationalRoleSummaryDto> OperationalRoles);

public record StaffRoleOptionDto(Guid Id, string Title, string FunctionalGroup);
public record OperationalRoleSummaryDto(Guid Id, string RoleKey, string Name, bool IsCustom);
public record CreateOperationalRoleDto(
    [property: System.ComponentModel.DataAnnotations.Required]
    [property: System.ComponentModel.DataAnnotations.StringLength(100, MinimumLength = 1)] string Name);

public record CreateStaffMemberDto(
    Guid VenueId, string? PositionTitle, IReadOnlyCollection<Guid>? OperationalRoleIds,
    string FirstName, string LastName, string? Email,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] EmploymentType EmploymentType,
    DateOnly? HireDate);

public record SetCompensationDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PayType PayType,
    decimal? HourlyRate,
    decimal? AnnualSalary,
    DateOnly EffectiveFrom);
public record TerminateStaffMemberDto(DateOnly TerminationDate, string Reason);
public record UpdateStaffMemberDto(
    string? FirstName, string? LastName, string? Email,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] EmploymentType? EmploymentType,
    DateOnly? HireDate,
    string? Phone, string? AddressLine1, string? AddressLine2, string? City, string? Region, string? PostalCode,
    string? PositionTitle, IReadOnlyCollection<Guid>? OperationalRoleIds);
public record RehireStaffMemberDto(DateOnly RehireDate);

[ApiController]
[Route("api/v1/staff-members")]
[RequireModuleEntitlement("staff_hr_access")]
public class StaffMembersController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly StaffManagementService _service;
    private readonly FileUploadService _fileUploadService;
    private readonly TenantStorageQuotaService _storageQuota;

    public StaffMembersController(
        AppDbContext db,
        StaffManagementService service,
        FileUploadService fileUploadService,
        TenantStorageQuotaService storageQuota)
    {
        _db = db;
        _service = service;
        _fileUploadService = fileUploadService;
        _storageQuota = storageQuota;
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> List(
        [FromQuery] Guid? venueId, [FromQuery] EmploymentStatus? status, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.StaffMembers.AsNoTracking().AsQueryable();
        if (venueId is not null)
            query = query.Where(s => s.VenueId == venueId);
        if (status is not null)
            query = query.Where(s => s.EmploymentStatus == status);

        var result = await query
            .OrderBy(s => s.LastName).ThenBy(s => s.FirstName)
            .Select(s => new StaffMemberDto(s.Id, s.FirstName, s.LastName, s.Email,
                s.EmploymentStatus.ToString(), s.EmploymentType.ToString(), s.HireDate, s.PositionTitle,
                s.OperationalRoleAssignments.Select(assignment => new OperationalRoleSummaryDto(
                    assignment.OperationalRole!.Id, assignment.OperationalRole.RoleKey,
                    assignment.OperationalRole.Name, assignment.OperationalRole.IsCustom)).ToList()))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("roles")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListRoles(CancellationToken ct)
    {
        var roles = await _db.StaffRoles.AsNoTracking()
            .OrderBy(role => role.Title)
            .Select(role => new { role.Id, role.Title, role.FunctionalGroup })
            .ToListAsync(ct);

        return Ok(roles.Select(role => new StaffRoleOptionDto(
            role.Id, role.Title, role.FunctionalGroup.ToString())));
    }

    [HttpGet("operational-roles")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListOperationalRoles(CancellationToken ct)
    {
        var roles = await _service.ListOperationalRolesAsync(ct);
        return Ok(roles.Select(role => new OperationalRoleSummaryDto(
            role.Id, role.RoleKey, role.Name, role.IsCustom)));
    }

    [HttpPost("operational-roles")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateOperationalRole(
        [FromBody] CreateOperationalRoleDto dto, CancellationToken ct)
    {
        var result = await _service.CreateOperationalRoleAsync(dto.Name, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });

        return StatusCode(StatusCodes.Status201Created, new { id = result.OperationalRoleId });
    }

    [HttpPut("operational-roles/{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RenameOperationalRole(
        Guid id, [FromBody] CreateOperationalRoleDto dto, CancellationToken ct)
    {
        var result = await _service.RenameOperationalRoleAsync(id, dto.Name, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpDelete("operational-roles/{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> DeleteOperationalRole(Guid id, CancellationToken ct)
    {
        var result = await _service.DeleteOperationalRoleAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var staff = await _db.StaffMembers.AsNoTracking()
            .Include(member => member.OperationalRoleAssignments)
            .ThenInclude(assignment => assignment.OperationalRole)
            .FirstOrDefaultAsync(s => s.Id == id, ct);
        if (staff is null)
            return NotFound();

        return Ok(new
        {
            staff.Id, staff.VenueId, staff.StaffRoleId, staff.FirstName, staff.LastName,
            staff.PositionTitle,
            OperationalRoles = staff.OperationalRoleAssignments.Select(assignment =>
                new OperationalRoleSummaryDto(assignment.OperationalRole!.Id, assignment.OperationalRole.RoleKey,
                    assignment.OperationalRole.Name, assignment.OperationalRole.IsCustom)).ToArray(),
            staff.Email, staff.Phone, staff.AddressLine1, staff.AddressLine2, staff.City,
            staff.Region, staff.PostalCode, staff.PhotoUrl, EmploymentStatus = staff.EmploymentStatus.ToString(),
            EmploymentType = staff.EmploymentType.ToString(), staff.HireDate,
            staff.TerminationDate, staff.TerminationReason
        });
    }

    /// <summary>
    /// EmploymentType/HireDate are edited directly here (they're
    /// employment-record fields, not contact info); everything else
    /// goes through StaffManagementService.UpdateAsync, which owns the
    /// contact-field validation. Two write paths in one endpoint isn't
    /// ideal, but splitting FirstName/LastName/Email between "goes
    /// through the service" and "edited directly" depending on which
    /// other field changed in the same request would be worse — this
    /// keeps the request/response shape as one PUT.
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateStaffMemberDto dto, CancellationToken ct)
    {
        var result = await _service.UpdateAsync(id, new UpdateStaffMemberRequest(
            dto.FirstName, dto.LastName, dto.Email, dto.Phone,
            dto.AddressLine1, dto.AddressLine2, dto.City, dto.Region, dto.PostalCode,
            dto.PositionTitle, dto.OperationalRoleIds), ct);

        if (!result.Success)
            return Conflict(new { error = result.Error });

        if (dto.EmploymentType.HasValue || dto.HireDate.HasValue)
        {
            var staff = await _db.StaffMembers.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (staff is null)
                return NotFound();

            if (dto.EmploymentType.HasValue) staff.EmploymentType = dto.EmploymentType.Value;
            if (dto.HireDate.HasValue) staff.HireDate = dto.HireDate;

            await _db.SaveChangesAsync(ct);
        }

        return Ok();
    }

    [HttpPost("{id:guid}/rehire")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Rehire(Guid id, [FromBody] RehireStaffMemberDto dto, CancellationToken ct)
    {
        var result = await _service.RehireAsync(id, dto.RehireDate, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Same List() query, just filtered to a free-text match on name/
    /// email instead of venue/status — kept as a separate action
    /// rather than overloading List with a `q` param, since "search"
    /// and "browse the roster" are different enough call sites
    /// (a picker autocomplete vs a management table) to want a
    /// distinct, smaller response shape.
    /// </summary>
    [HttpGet("search")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Search([FromQuery] string q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q))
            return Ok(Array.Empty<object>());

        var pattern = $"%{q}%";
        var results = await _db.StaffMembers.AsNoTracking()
            .Where(s => s.IsActive && (
                EF.Functions.ILike(s.FirstName, pattern) ||
                EF.Functions.ILike(s.LastName, pattern) ||
                (s.Email != null && EF.Functions.ILike(s.Email, pattern))))
            .OrderBy(s => s.LastName).ThenBy(s => s.FirstName)
            .Take(20)
            .Select(s => new { s.Id, s.FirstName, s.LastName, s.Email })
            .ToListAsync(ct);

        return Ok(results);
    }

    /// <summary>
    /// Replaces any existing photo — the old FileUpload row and its
    /// underlying file are left behind (see 043_file_uploads.sql's
    /// doc comment on why), only the staff_members.photo_url pointer
    /// moves.
    /// </summary>
    [HttpPost("{id:guid}/photo")]
    [Authorize(Roles = "Owner,Manager")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadPhoto(Guid id, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file was uploaded." });

        var staff = await _db.StaffMembers.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (staff is null)
            return NotFound();

        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(null, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(staff.TenantId, ct);
        staff.PhotoUrl = result.Url;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Ok(new { photoUrl = result.Url });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateStaffMemberDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(
            new CreateStaffMemberRequest(dto.VenueId, dto.PositionTitle, dto.OperationalRoleIds,
                dto.FirstName, dto.LastName, dto.Email, dto.EmploymentType, dto.HireDate), ct);

        return result.Success ? Ok(new { id = result.StaffMemberId }) : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Pay-rate visibility and changes are restricted to Owner, not
    /// Owner+Manager like most other staff-management actions — this
    /// is compensation data, a step above ordinary operational
    /// sensitivity.
    /// </summary>
    [HttpPost("{id:guid}/compensation")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> SetCompensation(Guid id, [FromBody] SetCompensationDto dto, CancellationToken ct)
    {
        var result = await _service.SetCompensationAsync(
            new SetCompensationRequest(id, dto.PayType, dto.HourlyRate, dto.AnnualSalary, dto.EffectiveFrom), ct);

        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/terminate")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Terminate(Guid id, [FromBody] TerminateStaffMemberDto dto, CancellationToken ct)
    {
        var result = await _service.TerminateAsync(id, dto.TerminationDate, dto.Reason, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpGet("{id:guid}/compensation")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> GetCompensationHistory(Guid id, CancellationToken ct)
    {
        var history = await _db.Set<StaffCompensation>().AsNoTracking()
            .Where(c => c.StaffMemberId == id)
            .OrderByDescending(c => c.EffectiveFrom)
            .Select(c => new
            {
                c.Id, PayType = c.PayType.ToString(), c.HourlyRate, c.AnnualSalary,
                c.EffectiveFrom, c.EffectiveTo
            })
            .ToListAsync(ct);

        return Ok(history);
    }
}

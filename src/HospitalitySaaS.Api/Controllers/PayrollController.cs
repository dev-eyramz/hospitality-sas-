using HospitalitySaaS.Application.Payroll;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record RunPayrollDto(DateOnly PeriodStart, DateOnly PeriodEnd);
public record UpdatePayrollRunDto(DateOnly? PeriodStart, DateOnly? PeriodEnd);
public record UpdatePayrollSettingsDto(
    decimal OvertimeThresholdHours,
    decimal OvertimeMultiplier,
    bool IncludeTipsInPayroll,
    int WeekStartDay = 0);

/// <summary>
/// Every action here is Owner-only. Payroll involves real money and
/// compensation data — a step above the Owner/Manager split used
/// elsewhere in this API.
/// </summary>
[ApiController]
[Route("api/v1/payroll")]
[Authorize(Roles = "Owner")]
public class PayrollController : ControllerBase
{
    private readonly PayrollService _payrollService;
    private readonly AppDbContext _db;

    public PayrollController(PayrollService payrollService, AppDbContext db)
    {
        _payrollService = payrollService;
        _db = db;
    }

    [HttpPost("runs")]
    public async Task<IActionResult> RunPayroll([FromBody] RunPayrollDto dto, CancellationToken ct)
    {
        var result = await _payrollService.RunPayrollAsync(new RunPayrollRequest(dto.PeriodStart, dto.PeriodEnd), ct);
        return result.Success ? Ok(new { id = result.PayrollRunId }) : Conflict(new { error = result.Error });
    }

    [HttpGet("runs/{id:guid}")]
    public async Task<IActionResult> GetRun(Guid id, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().AsNoTracking()
            .Include(r => r.LineItems).ThenInclude(l => l.StaffMember)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (run is null)
            return NotFound();

        return Ok(new
        {
            run.Id,
            run.PeriodStart,
            run.PeriodEnd,
            Status = run.Status.ToString(),
            run.CreatedAt,
            run.FinalizedAt,
            run.PaidAt,
            TotalGross = run.LineItems.Sum(l => l.GrossPay),
            Lines = run.LineItems.Select(l => new
            {
                l.StaffMemberId,
                StaffMemberName = l.StaffMember == null ? null : $"{l.StaffMember.FirstName} {l.StaffMember.LastName}",
                PayType = l.PayTypeSnapshot.ToString(),
                l.RegularHours,
                l.OvertimeHours,
                l.OpenEntryCount,
                l.UnapprovedEntryCount,
                l.TipsAllocated,
                l.HourlyRateSnapshot,
                l.SalarySnapshot,
                l.GrossPay
            })
        });
    }

    [HttpGet("runs")]
    public async Task<IActionResult> ListRuns(CancellationToken ct)
    {
        var runs = await _db.Set<PayrollRun>().AsNoTracking()
            .Include(r => r.LineItems)
            .OrderByDescending(r => r.PeriodStart)
            .Select(r => new
            {
                r.Id, r.PeriodStart, r.PeriodEnd, Status = r.Status.ToString(),
                TotalGross = r.LineItems.Sum(l => l.GrossPay)
            })
            .ToListAsync(ct);

        return Ok(runs);
    }

    [HttpPost("runs/{id:guid}/finalize")]
    public async Task<IActionResult> Finalize(Guid id, CancellationToken ct)
    {
        var result = await _payrollService.FinalizeAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("runs/{id:guid}/mark-paid")]
    public async Task<IActionResult> MarkPaid(Guid id, CancellationToken ct)
    {
        var result = await _payrollService.MarkPaidAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("runs/{id:guid}/void")]
    public async Task<IActionResult> Void(Guid id, CancellationToken ct)
    {
        var result = await _payrollService.VoidAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPut("runs/{id:guid}")]
    public async Task<IActionResult> UpdateRun(Guid id, [FromBody] UpdatePayrollRunDto dto, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null)
            return NotFound();

        if (run.Status != PayrollRunStatus.Draft)
            return Conflict(new { error = $"Cannot update payroll run in '{run.Status}' status." });

        if (dto.PeriodStart is not null)
            run.PeriodStart = dto.PeriodStart.Value;
        if (dto.PeriodEnd is not null)
            run.PeriodEnd = dto.PeriodEnd.Value;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("runs/{id:guid}")]
    public async Task<IActionResult> DeleteRun(Guid id, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>()
            .Include(r => r.LineItems)
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null)
            return NotFound();

        if (run.Status != PayrollRunStatus.Draft)
            return Conflict(new { error = $"Cannot delete payroll run in '{run.Status}' status." });

        _db.Set<PayrollLineItem>().RemoveRange(run.LineItems);
        _db.Set<PayrollRun>().Remove(run);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Closes "Overtime rules configuration" and exposes
    /// "Tip allocation in payroll"'s opt-in flag — see
    /// PayrollService.GetPayrollSettingsAsync's doc comment for the
    /// fallback-to-defaults behavior when a tenant has no row yet.
    /// </summary>
    [HttpGet("overtime-rules")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetOvertimeRules(CancellationToken ct)
    {
        var settings = await _payrollService.GetPayrollSettingsAsync(ct);
        return Ok(new
        {
            settings.OvertimeThresholdHours,
            settings.OvertimeMultiplier,
            settings.IncludeTipsInPayroll,
            settings.WeekStartDay
        });
    }

    [HttpPut("overtime-rules")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> UpdateOvertimeRules([FromBody] UpdatePayrollSettingsDto dto, CancellationToken ct)
    {
        if (dto.OvertimeThresholdHours <= 0)
            return BadRequest(new { error = "OvertimeThresholdHours must be greater than zero." });
        if (dto.OvertimeMultiplier < 1)
            return BadRequest(new { error = "OvertimeMultiplier must be at least 1." });
        if (dto.WeekStartDay is < 0 or > 6)
            return BadRequest(new { error = "WeekStartDay must be between 0 (Sunday) and 6 (Saturday)." });

        await _payrollService.UpdatePayrollSettingsAsync(
            dto.OvertimeThresholdHours, dto.OvertimeMultiplier, dto.IncludeTipsInPayroll, dto.WeekStartDay, ct);
        return Ok();
    }
}

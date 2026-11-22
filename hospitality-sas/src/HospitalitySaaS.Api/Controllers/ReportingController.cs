using HospitalitySaaS.Application.Reporting;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record CreateSavedReportDto(string Name, ReportType ReportType, Guid? VenueId, string? Configuration);
public record UpdateSavedReportDto(string? Name, ReportType? ReportType, Guid? VenueId, string? Configuration);

/// <summary>
/// Owner/Manager only across the board — revenue, labor cost %, and
/// sales breakdowns are management-level operational data, not
/// something every Staff account should see (same sensitivity class
/// as StaffMembersController.List).
/// </summary>
[ApiController]
[Route("api/v1/reports")]
[Authorize(Roles = "Owner,Manager")]
public class ReportingController : ControllerBase
{
    private readonly ReportingService _service;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public ReportingController(ReportingService service, AppDbContext db, ITenantContext tenantContext)
    {
        _service = service;
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet("sales-summary")]
    public async Task<IActionResult> SalesSummary([FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var summary = await _service.GetSalesSummaryAsync(venueId, from, to, ct);
        return Ok(summary);
    }

    [HttpGet("sales-by-item")]
    public async Task<IActionResult> SalesByItem([FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var lines = await _service.GetSalesByItemAsync(venueId, from, to, ct);
        return Ok(lines);
    }

    [HttpGet("labor-cost")]
    public async Task<IActionResult> LaborCost([FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var report = await _service.GetLaborCostPercentAsync(venueId, from, to, ct);
        return Ok(report);
    }

    [HttpGet("low-stock")]
    public async Task<IActionResult> LowStock([FromQuery] Guid venueId, CancellationToken ct)
    {
        var lines = await _service.GetLowStockReportAsync(venueId, ct);
        return Ok(new { count = lines.Count, items = lines });
    }

    /// <summary>
    /// NOT a full P&L — see ReportingService.GetOperatingPnLAsync's
    /// doc comment for exactly what's missing (COGS, overhead) and
    /// why. Named to reflect that honestly rather than promising more
    /// than this data can back.
    /// </summary>
    [HttpGet("pnl")]
    public async Task<IActionResult> OperatingPnL([FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var report = await _service.GetOperatingPnLAsync(venueId, from, to, ct);
        return Ok(report);
    }

    [HttpGet("sales-hourly")]
    public async Task<IActionResult> SalesHourly([FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var buckets = await _service.GetHourlySalesAsync(venueId, from, to, ct);
        return Ok(buckets);
    }

    [HttpGet("staff-performance")]
    public async Task<IActionResult> StaffPerformance([FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var lines = await _service.GetStaffPerformanceAsync(venueId, from, to, ct);
        return Ok(lines);
    }

    [HttpGet("kitchen")]
    public async Task<IActionResult> KitchenPerformance(
        [FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to,
        [FromQuery] int slaMinutes, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var report = await _service.GetKitchenPerformanceAsync(venueId, from, to, slaMinutes <= 0 ? 15 : slaMinutes, ct);
        return Ok(report);
    }

    /// <summary>
    /// Tenant-wide (no venueId) — see
    /// ReportingService.GetCustomerReportAsync's doc comment for the
    /// caveat on data freshness before trusting this.
    /// </summary>
    [HttpGet("customers")]
    public async Task<IActionResult> CustomerReport(CancellationToken ct)
    {
        var report = await _service.GetCustomerReportAsync(ct);
        return Ok(report);
    }

    /// <summary>
    /// Comparison against the immediately-preceding period of the same
    /// length — see ReportingService.GetComparisonAsync's doc comment
    /// for how "MoM"/"WoW" reduces to just picking a date range.
    /// </summary>
    [HttpGet("comparison")]
    public async Task<IActionResult> Comparison([FromQuery] Guid venueId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        var report = await _service.GetComparisonAsync(venueId, from, to, ct);
        return Ok(report);
    }

    /// <summary>
    /// Rollup of a handful of the reports above, for a single
    /// at-a-glance dashboard call instead of five separate requests.
    /// today/monthToDate use the venue's own local sense of "today" —
    /// actually just UTC "today," since this codebase has no
    /// per-venue timezone setting (a real gap: a venue in a different
    /// timezone than UTC will see its "today" figures roll over at the
    /// wrong wall-clock moment). Flagged, not silently assumed correct.
    /// </summary>
    [HttpGet("~/api/v1/dashboard/kpis")]
    public async Task<IActionResult> DashboardKpis([FromQuery] Guid venueId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var monthStart = new DateOnly(today.Year, today.Month, 1);

        var todaySummary = await _service.GetSalesSummaryAsync(venueId, today, today, ct);
        var monthSummary = await _service.GetSalesSummaryAsync(venueId, monthStart, today, ct);
        var lowStock = await _service.GetLowStockReportAsync(venueId, ct);

        var openOrders = await _db.Set<Order>().AsNoTracking()
            .CountAsync(o => o.VenueId == venueId && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled, ct);

        return Ok(new
        {
            TodayRevenue = todaySummary.Revenue,
            TodayOrderCount = todaySummary.OrderCount,
            MonthToDateRevenue = monthSummary.Revenue,
            OpenOrderCount = openOrders,
            LowStockCount = lowStock.Count
        });
    }

    // =================================================================
    // Saved reports CRUD
    // =================================================================

    [HttpPost("saved-reports")]
    public async Task<IActionResult> CreateSavedReport([FromBody] CreateSavedReportDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        var report = new SavedReport
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Name = dto.Name,
            ReportType = dto.ReportType,
            VenueId = dto.VenueId,
            Configuration = dto.Configuration,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<SavedReport>().Add(report);
        await _db.SaveChangesAsync(ct);
        return Ok(new { id = report.Id });
    }

    [HttpGet("saved-reports")]
    public async Task<IActionResult> ListSavedReports(CancellationToken ct)
    {
        var reports = await _db.Set<SavedReport>().AsNoTracking()
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new
            {
                r.Id, r.Name, ReportType = r.ReportType.ToString(),
                r.VenueId, r.Configuration, r.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(reports);
    }

    [HttpGet("saved-reports/{id:guid}")]
    public async Task<IActionResult> GetSavedReport(Guid id, CancellationToken ct)
    {
        var report = await _db.Set<SavedReport>().AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        if (report is null)
            return NotFound();

        return Ok(new
        {
            report.Id, report.Name, ReportType = report.ReportType.ToString(),
            report.VenueId, report.Configuration, report.CreatedAt
        });
    }

    [HttpPut("saved-reports/{id:guid}")]
    public async Task<IActionResult> UpdateSavedReport(Guid id, [FromBody] UpdateSavedReportDto dto, CancellationToken ct)
    {
        var report = await _db.Set<SavedReport>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (report is null)
            return NotFound();

        if (dto.Name is not null)
            report.Name = dto.Name;
        if (dto.ReportType is not null)
            report.ReportType = dto.ReportType.Value;
        if (dto.VenueId is not null)
            report.VenueId = dto.VenueId;
        if (dto.Configuration is not null)
            report.Configuration = dto.Configuration;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("saved-reports/{id:guid}")]
    public async Task<IActionResult> DeleteSavedReport(Guid id, CancellationToken ct)
    {
        var report = await _db.Set<SavedReport>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (report is null)
            return NotFound();

        _db.Set<SavedReport>().Remove(report);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    // =================================================================
    // Export
    // =================================================================

    /// <summary>
    /// CSV ONLY — the audit's endpoint shape was
    /// "?format=csv|xlsx|pdf"; xlsx/pdf are deliberately NOT
    /// implemented here. Both would need a new charting/spreadsheet
    /// library (ClosedXML for xlsx, QuestPDF or similar for pdf) added
    /// to this project, and — same reasoning as SmtpEmailSender's doc
    /// comment on why it isn't MailKit — this environment has no way
    /// to verify a new NuGet package actually resolves and restores
    /// cleanly. CSV needs nothing beyond what's already in the BCL, so
    /// it's the one format built for real here; a request for xlsx or
    /// pdf gets a clear 400, not a silent fallback to CSV pretending
    /// to be what was asked for.
    ///
    /// Only sales-summary and sales-by-item are wired up — the export
    /// shape genuinely differs per report (a single summary row vs. a
    /// list of item lines vs. an hourly distribution), so this isn't a
    /// generic "export anything" serializer; each supported type has
    /// its own column mapping below.
    /// </summary>
    [HttpGet("{reportType}/export")]
    public async Task<IActionResult> Export(
        string reportType, [FromQuery] string format, [FromQuery] Guid venueId,
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        if (!string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = $"Export format '{format}' is not supported. Only 'csv' is implemented — see this endpoint's doc comment." });

        if (to < from)
            return BadRequest("'to' must be on or after 'from'.");

        string csv;
        string fileName;

        switch (reportType.ToLowerInvariant())
        {
            case "sales-summary":
                var summary = await _service.GetSalesSummaryAsync(venueId, from, to, ct);
                csv = "Revenue,TaxCollected,TipsCollected,OrderCount,AverageOrderValue\n" +
                      $"{summary.Revenue},{summary.TaxCollected},{summary.TipsCollected},{summary.OrderCount},{summary.AverageOrderValue}";
                fileName = "sales-summary.csv";
                break;

            case "sales-by-item":
                var items = await _service.GetSalesByItemAsync(venueId, from, to, ct);
                csv = "MenuItemName,QuantitySold,Revenue\n" +
                      string.Join("\n", items.Select(i => $"{EscapeCsv(i.MenuItemName)},{i.QuantitySold},{i.Revenue}"));
                fileName = "sales-by-item.csv";
                break;

            default:
                return BadRequest(new { error = $"Export for report type '{reportType}' is not implemented. Supported: sales-summary, sales-by-item." });
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(csv);
        return File(bytes, "text/csv", fileName);
    }

    private static string EscapeCsv(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;

    /// <summary>
    /// Per-customer leaderboard version of the "customers" aggregate
    /// above — same data-freshness caveat applies (see
    /// ReportingService.GetCustomerReportAsync's doc comment).
    /// </summary>
    [HttpGet("customer-ltv")]
    public async Task<IActionResult> CustomerLtv([FromQuery] int top, CancellationToken ct)
    {
        var lines = await _service.GetCustomerLtvLeaderboardAsync(top <= 0 ? 20 : top, ct);
        return Ok(lines);
    }

    [HttpGet("inventory-valuation")]
    public async Task<IActionResult> InventoryValuation([FromQuery] Guid venueId, CancellationToken ct)
    {
        var report = await _service.GetInventoryValuationAsync(venueId, ct);
        return Ok(report);
    }
}

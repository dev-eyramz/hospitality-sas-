using HospitalitySaaS.Application.Reporting;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateSavedReportDto(
    string Name,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] ReportType ReportType,
    Guid? VenueId,
    string? Configuration);
public record UpdateSavedReportDto(
    string? Name,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] ReportType? ReportType,
    Guid? VenueId,
    string? Configuration);

/// <summary>
/// Owner/Manager only across the board — revenue, labor cost %, and
/// sales breakdowns are management-level operational data, not
/// something every Staff account should see (same sensitivity class
/// as StaffMembersController.List).
/// </summary>
[ApiController]
[Route("api/v1/reports")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("reporting_analytics")]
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
    /// Export support is implemented per report type with explicit column mappings.
    /// Supported formats: csv, xlsx (best-effort Open XML), pdf (best-effort simple PDF).
    /// Venue/date requirements vary by report (mirrors the underlying report endpoints).
    /// </summary>
    [HttpGet("{reportType}/export")]
    public async Task<IActionResult> Export(
        string reportType,
        [FromQuery] string format,
        [FromQuery] Guid? venueId,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int? slaMinutes,
        [FromQuery] int? top,
        CancellationToken ct)
    {
        var normalizedFormat = (format ?? "csv").Trim().ToLowerInvariant();
        if (normalizedFormat is not ("csv" or "xlsx" or "pdf"))
            return BadRequest(new { error = $"Export format '{format}' is not supported. Supported formats: csv, xlsx, pdf." });

        bool NeedsRange(DateOnly? f, DateOnly? t, out string? error)
        {
            if (f is null || t is null) { error = "'from' and 'to' are required for this report export."; return false; }
            if (t < f) { error = "'to' must be on or after 'from'."; return false; }
            error = null; return true;
        }
        bool NeedsVenue(Guid? v, out string? error)
        {
            if (v is null || v == Guid.Empty) { error = "'venueId' is required for this report export."; return false; }
            error = null; return true;
        }

        string csv;
        string fileName;
        var key = reportType.ToLowerInvariant();

        // Validate required parameters per report type before querying.
        switch (key)
        {
            case "sales-summary":
            case "sales-by-item":
            case "labor-cost":
            case "pnl":
            case "sales-hourly":
            case "staff-performance":
            case "kitchen":
            case "comparison":
                if (!NeedsVenue(venueId, out var reqVenueErr)) return BadRequest(new { error = reqVenueErr });
                if (!NeedsRange(from, to, out var reqRangeErr)) return BadRequest(new { error = reqRangeErr });
                break;
            case "low-stock":
            case "inventory-valuation":
                if (!NeedsVenue(venueId, out reqVenueErr)) return BadRequest(new { error = reqVenueErr });
                break;
            case "customers":
            case "customer-ltv":
                break;
            default:
                return BadRequest(new { error = $"Export for report type '{reportType}' is not implemented." });
        }

        switch (key)
        {
            case "sales-summary":
                var summary = await _service.GetSalesSummaryAsync(venueId!.Value, from!.Value, to!.Value, ct);
                csv = "Revenue,TaxCollected,TipsCollected,OrderCount,AverageOrderValue\n" +
                      $"{summary.Revenue},{summary.TaxCollected},{summary.TipsCollected},{summary.OrderCount},{summary.AverageOrderValue}";
                fileName = "sales-summary.csv";
                break;

            case "sales-by-item":
                var items = await _service.GetSalesByItemAsync(venueId!.Value, from!.Value, to!.Value, ct);
                csv = "MenuItemName,QuantitySold,Revenue\n" +
                      string.Join("\n", items.Select(i => $"{EscapeCsv(i.MenuItemName)},{i.QuantitySold},{i.Revenue}"));
                fileName = "sales-by-item.csv";
                break;

            case "labor-cost":
                var labor = await _service.GetLaborCostPercentAsync(venueId!.Value, from!.Value, to!.Value, ct);
                csv = "LaborCost,Revenue,LaborCostPercentage\n" +
                      $"{labor.LaborCost},{labor.Revenue},{labor.LaborCostPercentage?.ToString() ?? string.Empty}";
                fileName = "labor-cost.csv";
                break;

            case "pnl":
                var pnl = await _service.GetOperatingPnLAsync(venueId!.Value, from!.Value, to!.Value, ct);
                csv = "PeriodStart,PeriodEnd,Revenue,LaborCost,NetBeforeCogsAndOverhead\n" +
                      $"{pnl.PeriodStart:yyyy-MM-dd},{pnl.PeriodEnd:yyyy-MM-dd},{pnl.Revenue},{pnl.LaborCost},{pnl.NetBeforeCogsAndOverhead}";
                fileName = "operating-pnl.csv";
                break;

            case "sales-hourly":
                var hourly = await _service.GetHourlySalesAsync(venueId!.Value, from!.Value, to!.Value, ct);
                csv = "Hour,Revenue,OrderCount\n" +
                      string.Join("\n", hourly.Select(h => $"{h.Hour},{h.Revenue},{h.OrderCount}"));
                fileName = "sales-hourly.csv";
                break;

            case "staff-performance":
                var staff = await _service.GetStaffPerformanceAsync(venueId!.Value, from!.Value, to!.Value, ct);
                csv = "StaffMemberId,StaffName,OrdersServed,TipsEarned,RevenueServed\n" +
                      string.Join("\n", staff.Select(s => $"{s.StaffMemberId},{EscapeCsv(s.StaffName)},{s.OrdersServed},{s.TipsEarned},{s.RevenueServed}"));
                fileName = "staff-performance.csv";
                break;

            case "kitchen":
                var kitchen = await _service.GetKitchenPerformanceAsync(venueId!.Value, from!.Value, to!.Value, slaMinutes is > 0 ? slaMinutes.Value : 15, ct);
                csv = "TicketCount,AverageTicketMinutes,LatePercent,SlaMinutes\n" +
                      $"{kitchen.TicketCount},{kitchen.AverageTicketMinutes},{kitchen.LatePercent},{kitchen.SlaMinutes}";
                fileName = "kitchen-performance.csv";
                break;

            case "comparison":
                var comparison = await _service.GetComparisonAsync(venueId!.Value, from!.Value, to!.Value, ct);
                csv = "Period,Revenue,TaxCollected,TipsCollected,OrderCount,AverageOrderValue\n" +
                      $"Current,{comparison.Current.Revenue},{comparison.Current.TaxCollected},{comparison.Current.TipsCollected},{comparison.Current.OrderCount},{comparison.Current.AverageOrderValue}\n" +
                      $"Previous,{comparison.Previous.Revenue},{comparison.Previous.TaxCollected},{comparison.Previous.TipsCollected},{comparison.Previous.OrderCount},{comparison.Previous.AverageOrderValue}\n" +
                      $"ChangePercent,{comparison.RevenueChangePercent},,,,";
                fileName = "period-comparison.csv";
                break;

            case "customers":
                var customers = await _service.GetCustomerReportAsync(ct);
                csv = "TotalCustomers,RepeatCustomers,RepeatRate,AverageLifetimeValue\n" +
                      $"{customers.TotalCustomers},{customers.RepeatCustomers},{customers.RepeatRate},{customers.AverageLifetimeValue}";
                fileName = "customers.csv";
                break;

            case "customer-ltv":
                var ltv = await _service.GetCustomerLtvLeaderboardAsync(top is > 0 ? top.Value : 20, ct);
                csv = "CustomerId,CustomerName,LifetimeValue,VisitCount\n" +
                      string.Join("\n", ltv.Select(c => $"{c.CustomerId},{EscapeCsv(c.CustomerName)},{c.LifetimeValue},{c.VisitCount}"));
                fileName = "customer-ltv.csv";
                break;

            case "low-stock":
                var lowStock = await _service.GetLowStockReportAsync(venueId!.Value, ct);
                csv = "InventoryItemId,Name,CurrentQuantity,ReorderThreshold\n" +
                      string.Join("\n", lowStock.Select(i => $"{i.InventoryItemId},{EscapeCsv(i.Name)},{i.CurrentQuantity},{i.ReorderThreshold}"));
                fileName = "low-stock.csv";
                break;

            case "inventory-valuation":
                var valuation = await _service.GetInventoryValuationAsync(venueId!.Value, ct);
                var valuationRows = valuation.Lines.Select(i => $"{i.InventoryItemId},{EscapeCsv(i.Name)},{i.CurrentQuantity},{i.UnitCost?.ToString() ?? string.Empty},{i.Value?.ToString() ?? string.Empty}");
                csv = "TotalValue,ItemsMissingCost\n" +
                      $"{valuation.TotalValue},{valuation.ItemsMissingCost}\n\n" +
                      "InventoryItemId,Name,CurrentQuantity,UnitCost,Value\n" +
                      string.Join("\n", valuationRows);
                fileName = "inventory-valuation.csv";
                break;

            default:
                return BadRequest(new { error = $"Export for report type '{reportType}' is not implemented." });
        }

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        return normalizedFormat switch
        {
            "xlsx" => File(BuildSimpleXlsx(csv), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", baseName + ".xlsx"),
            "pdf" => File(BuildSimplePdf(baseName, csv), "application/pdf", baseName + ".pdf"),
            _ => File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv", baseName + ".csv"),
        };
    }

    private static string EscapeCsv(string? value)
    {
        value ??= string.Empty;
        return value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }

    private static byte[] BuildSimpleXlsx(string csv)
    {
        var rows = ParseCsv(csv);
        using var ms = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            void AddEntry(string path, string content)
            {
                var entry = archive.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open(), System.Text.Encoding.UTF8);
                writer.Write(content);
            }

            AddEntry("[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            AddEntry("_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            AddEntry("xl/workbook.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Report" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            AddEntry("xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);

            var sb = new System.Text.StringBuilder();
            sb.Append("""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            for (var r = 0; r < rows.Count; r++)
            {
                sb.Append("<row r=\"").Append(r + 1).Append("\">");
                for (var c = 0; c < rows[r].Count; c++)
                {
                    var cellRef = ColumnName(c) + (r + 1);
                    var value = rows[r][c] ?? string.Empty;
                    if (decimal.TryParse(value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out _))
                        sb.Append("<c r=\"").Append(cellRef).Append("\"><v>").Append(System.Security.SecurityElement.Escape(value)).Append("</v></c>");
                    else
                        sb.Append("<c r=\"").Append(cellRef).Append("\" t=\"inlineStr\"><is><t>").Append(System.Security.SecurityElement.Escape(value)).Append("</t></is></c>");
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData></worksheet>");
            AddEntry("xl/worksheets/sheet1.xml", sb.ToString());
        }
        return ms.ToArray();
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        var i = index;
        while (i >= 0)
        {
            name = (char)('A' + (i % 26)) + name;
            i = (i / 26) - 1;
        }
        return name;
    }

    private static byte[] BuildSimplePdf(string title, string csv)
    {
        var rows = ParseCsv(csv);
        var lines = new List<string> { title, string.Empty };
        foreach (var row in rows)
            lines.Add(string.Join(" | ", row));

        static string Esc(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
        var text = new System.Text.StringBuilder();
        text.Append("BT /F1 10 Tf 40 800 Td 14 TL ");
        foreach (var line in lines.Take(60))
            text.Append('(').Append(Esc(line.Length > 110 ? line[..110] : line)).Append(") Tj T* ");
        text.Append("ET");
        var content = System.Text.Encoding.ASCII.GetBytes(text.ToString());

        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        var offsets = new List<long> { 0 };
        void Obj(int id, string body) { offsets.Add(ms.Position); writer.Write($"{id} 0 obj\n{body}\nendobj\n"); writer.Flush(); }
        writer.Write("%PDF-1.4\n"); writer.Flush();
        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
        Obj(4, $"<< /Length {content.Length} >>\nstream\n{System.Text.Encoding.ASCII.GetString(content)}\nendstream");
        Obj(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var xref = ms.Position;
        writer.Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++) writer.Write($"{offsets[i]:D10} 00000 n \n");
        writer.Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        writer.Flush();
        return ms.ToArray();
    }

    private static List<List<string>> ParseCsv(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else field.Append(ch);
            }
            else
            {
                if (ch == '"') inQuotes = true;
                else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
                else if (ch == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add(row); row = new List<string>(); }
                else if (ch != '\r') field.Append(ch);
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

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

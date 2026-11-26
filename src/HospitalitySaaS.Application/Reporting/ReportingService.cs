using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Reporting;

public record SalesSummary(
    decimal Revenue, decimal TaxCollected, decimal TipsCollected, int OrderCount, decimal AverageOrderValue);

public record ItemSalesLine(string MenuItemName, int QuantitySold, decimal Revenue);

public record LaborCostReport(decimal LaborCost, decimal Revenue, decimal? LaborCostPercentage);

public record LowStockReportLine(Guid InventoryItemId, string Name, decimal CurrentQuantity, decimal ReorderThreshold);

public record OperatingPnLReport(
    decimal Revenue, decimal LaborCost, decimal NetBeforeCogsAndOverhead, DateOnly PeriodStart, DateOnly PeriodEnd);

public record HourlySalesBucket(int Hour, decimal Revenue, int OrderCount);

public record StaffPerformanceLine(Guid StaffMemberId, string StaffName, int OrdersServed, decimal TipsEarned, decimal RevenueServed);

public record KitchenPerformanceReport(int TicketCount, double AverageTicketMinutes, double LatePercent, int SlaMinutes);

public record CustomerReport(int TotalCustomers, int RepeatCustomers, double RepeatRate, decimal AverageLifetimeValue);

public record ComparisonReport(SalesSummary Current, SalesSummary Previous, decimal RevenueChangePercent);
public record CustomerLtvLine(Guid CustomerId, string CustomerName, decimal LifetimeValue, int VisitCount);
public record InventoryValuationLine(Guid InventoryItemId, string Name, decimal CurrentQuantity, decimal? UnitCost, decimal? Value);
public record InventoryValuationReport(decimal TotalValue, int ItemsMissingCost, List<InventoryValuationLine> Lines);

/// <summary>
/// Read-only queries answering the operational questions the data
/// already supports but nothing previously exposed — "what's my labor
/// cost %" or "what's my best-seller" required hand-written SQL
/// before this existed. All queries scope to Completed orders only
/// for revenue figures (a cancelled or still-in-progress order isn't
/// realized revenue) and AsNoTracking throughout — this is a read
/// path, never a write path.
///
/// SCALE NOTE: these run directly against the primary AppDbContext,
/// same connection/role as the request-serving path. Fine at the data
/// volumes a single-venue or small-chain tenant produces; a real
/// analytics workload at scale (dashboards refreshing constantly
/// across a large multi-venue chain) would want a read replica or a
/// proper OLAP/warehouse path instead of competing with transactional
/// traffic on the same database. Not built here — flagging the
/// ceiling rather than pretending this scales indefinitely.
/// </summary>
public class ReportingService
{
    private readonly AppDbContext _db;

    public ReportingService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<SalesSummary> GetSalesSummaryAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var fromUtc = new DateTimeOffset(dateFrom.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toUtc = new DateTimeOffset(dateTo.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        var orders = await _db.Set<Order>().AsNoTracking()
            .Where(o => o.VenueId == venueId && o.Status == OrderStatus.Completed)
            .Where(o => o.PaymentStatus != PaymentStatus.Refunded)
            .Where(o => o.PlacedAt >= fromUtc && o.PlacedAt <= toUtc)
            .Select(o => new { o.Subtotal, o.Tax, o.DiscountAmount, o.TipAmount })
            .ToListAsync(ct);

        if (orders.Count == 0)
            return new SalesSummary(0, 0, 0, 0, 0);

        var revenue = orders.Sum(o => o.Subtotal + o.Tax - o.DiscountAmount);
        return new SalesSummary(
            Revenue: revenue,
            TaxCollected: orders.Sum(o => o.Tax),
            TipsCollected: orders.Sum(o => o.TipAmount),
            OrderCount: orders.Count,
            AverageOrderValue: Math.Round(revenue / orders.Count, 2));
    }

    public async Task<List<ItemSalesLine>> GetSalesByItemAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var fromUtc = new DateTimeOffset(dateFrom.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toUtc = new DateTimeOffset(dateTo.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        var groupedLines = await _db.Set<OrderLineItem>().AsNoTracking()
            .Join(_db.Set<Order>(), l => l.OrderId, o => o.Id, (l, o) => new { l, o })
            .Where(x => x.o.VenueId == venueId && x.o.Status == OrderStatus.Completed)
            .Where(x => x.o.PaymentStatus != PaymentStatus.Refunded)
            .Where(x => !x.l.IsVoided)
            .Where(x => x.o.PlacedAt >= fromUtc && x.o.PlacedAt <= toUtc)
            .GroupBy(x => x.l.MenuItemNameSnapshot)
            .Select(g => new
            {
                MenuItemName = g.Key,
                QuantitySold = g.Sum(x => x.l.Quantity),
                Revenue = g.Sum(x => x.l.LineTotal)
            })
            .OrderByDescending(line => line.Revenue)
            .ToListAsync(ct);

        return groupedLines
            .Select(line => new ItemSalesLine(line.MenuItemName, line.QuantitySold, line.Revenue))
            .ToList();
    }

    /// <summary>
    /// Labor cost against revenue for the SAME venue and period —
    /// payroll runs themselves are tenant-wide (a chain typically runs
    /// one payroll calendar across venues), but each line item traces
    /// back to a staff member who belongs to exactly one venue, so
    /// this filters payroll_line_items by that relationship rather
    /// than needing venue-scoped payroll runs.
    ///
    /// NOTE ON PERIOD ALIGNMENT: this sums gross pay from payroll runs
    /// whose period OVERLAPS [dateFrom, dateTo] — if your payroll
    /// periods don't line up cleanly with the date range you're
    /// reporting on (e.g. a biweekly payroll period spanning a
    /// requested single-week report), the labor cost figure reflects
    /// the whole overlapping payroll period(s), not a precise
    /// day-by-day proration. Stated as an approximation, not hidden.
    /// </summary>
    public async Task<LaborCostReport> GetLaborCostPercentAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var revenue = (await GetSalesSummaryAsync(venueId, dateFrom, dateTo, ct)).Revenue;

        var laborCost = await _db.Set<PayrollLineItem>().AsNoTracking()
            .Join(_db.Set<PayrollRun>(), l => l.PayrollRunId, r => r.Id, (l, r) => new { l, r })
            .Join(_db.Set<StaffMember>(), x => x.l.StaffMemberId, s => s.Id, (x, s) => new { x.l, x.r, s })
            .Where(x => x.s.VenueId == venueId)
            .Where(x => x.r.PeriodStart <= dateTo && x.r.PeriodEnd >= dateFrom)
            .SumAsync(x => x.l.GrossPay, ct);

        decimal? percentage = revenue > 0 ? Math.Round(laborCost / revenue * 100, 2) : null;

        return new LaborCostReport(laborCost, revenue, percentage);
    }

    public async Task<List<LowStockReportLine>> GetLowStockReportAsync(Guid venueId, CancellationToken ct)
    {
        return await _db.Set<InventoryItem>().AsNoTracking()
            .Where(i => i.VenueId == venueId && i.IsActive && i.CurrentQuantity <= i.ReorderThreshold)
            .OrderBy(i => i.CurrentQuantity)
            .Select(i => new LowStockReportLine(i.Id, i.Name, i.CurrentQuantity, i.ReorderThreshold))
            .ToListAsync(ct);
    }

    /// <summary>
    /// NOT A FULL P&L — this is "Revenue minus labor," nothing else.
    /// This codebase has no ingredient-cost/recipe-costing data (menu
    /// item cost calculation is itself a still-open audit gap) and no
    /// rent/overhead/other-expense tracking at all, so COGS and
    /// overhead simply aren't computable from what exists. Naming this
    /// "OperatingPnLReport" rather than "PnLReport" and calling the
    /// bottom line NetBeforeCogsAndOverhead (not "NetIncome" or
    /// "Profit") is deliberate — a genuine P&L implies those
    /// deductions happened, and they didn't. Reuses
    /// GetLaborCostPercentAsync's period-overlap approximation for
    /// labor cost — see that method's doc comment.
    /// </summary>
    public async Task<OperatingPnLReport> GetOperatingPnLAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var labor = await GetLaborCostPercentAsync(venueId, dateFrom, dateTo, ct);
        return new OperatingPnLReport(
            labor.Revenue, labor.LaborCost, labor.Revenue - labor.LaborCost, dateFrom, dateTo);
    }

    /// <summary>
    /// Hour-of-day (0-23, in UTC — see the same convention every other
    /// report in this class uses for PlacedAt) revenue/order-count
    /// distribution, summed across every day in [dateFrom, dateTo] —
    /// "what time of day do we do the most business," not a
    /// day-by-day timeline. All 24 hours are always returned, even
    /// ones with zero orders, so a caller can chart a full day without
    /// having to fill gaps themselves.
    /// </summary>
    public async Task<List<HourlySalesBucket>> GetHourlySalesAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var fromUtc = new DateTimeOffset(dateFrom.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toUtc = new DateTimeOffset(dateTo.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        var orders = await _db.Set<Order>().AsNoTracking()
            .Where(o => o.VenueId == venueId && o.Status == OrderStatus.Completed)
            .Where(o => o.PlacedAt >= fromUtc && o.PlacedAt <= toUtc)
            .Select(o => new { o.Total, o.PlacedAt })
            .ToListAsync(ct);

        var byHour = orders.GroupBy(o => o.PlacedAt.UtcDateTime.Hour)
            .ToDictionary(g => g.Key, g => (Revenue: g.Sum(o => o.Total), Count: g.Count()));

        return Enumerable.Range(0, 24)
            .Select(h => byHour.TryGetValue(h, out var bucket)
                ? new HourlySalesBucket(h, bucket.Revenue, bucket.Count)
                : new HourlySalesBucket(h, 0, 0))
            .ToList();
    }

    /// <summary>
    /// "Orders served" and "tips earned" attribute to
    /// Order.ServedByStaffMemberId — an order with no server assigned
    /// (e.g. a pure kitchen-fulfilled takeout order nobody delivered
    /// to a table) simply doesn't appear here for anyone, which is
    /// correct: crediting it to nobody is more honest than guessing.
    /// RevenueServed is the order Total, not just the tip — useful for
    /// "who's driving the most revenue," a different question than
    /// "who's earning the most tips."
    /// </summary>
    public async Task<List<StaffPerformanceLine>> GetStaffPerformanceAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var fromUtc = new DateTimeOffset(dateFrom.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toUtc = new DateTimeOffset(dateTo.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        var totals = await _db.Set<Order>().AsNoTracking()
            .Where(o => o.VenueId == venueId && o.Status == OrderStatus.Completed && o.ServedByStaffMemberId != null)
            .Where(o => o.PlacedAt >= fromUtc && o.PlacedAt <= toUtc)
            .GroupBy(o => o.ServedByStaffMemberId)
            .Select(g => new StaffPerformanceLine(
                g.Key!.Value, string.Empty, g.Count(), g.Sum(o => o.TipAmount), g.Sum(o => o.Total)))
            .ToListAsync(ct);

        if (totals.Count == 0)
            return totals;

        var staffIds = totals.Select(line => line.StaffMemberId).ToArray();
        var staffNames = await _db.Set<StaffMember>().AsNoTracking()
            .Where(staff => staff.VenueId == venueId && staffIds.Contains(staff.Id))
            .Select(staff => new { staff.Id, staff.FirstName, staff.LastName })
            .ToDictionaryAsync(staff => staff.Id, staff => $"{staff.FirstName} {staff.LastName}".Trim(), ct);

        return totals
            .Where(line => staffNames.ContainsKey(line.StaffMemberId))
            .Select(line => line with { StaffName = staffNames[line.StaffMemberId] })
            .OrderByDescending(line => line.RevenueServed)
            .ToList();
    }

    /// <summary>
    /// "Late" means a ticket's total time from FiredAt to ReadyAt (or,
    /// for one still open, from FiredAt to now) exceeded slaMinutes —
    /// a caller-supplied threshold, not a fixed one baked in here,
    /// since what counts as "too slow" genuinely varies by cuisine and
    /// venue. Tickets with no FiredAt/ReadyAt pair yet (still New/
    /// InProgress) count toward LatePercent using "now" as their
    /// elapsed time if they're already over the threshold, so a
    /// kitchen currently running behind shows that immediately rather
    /// than only after those tickets eventually complete.
    /// </summary>
    public async Task<KitchenPerformanceReport> GetKitchenPerformanceAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, int slaMinutes, CancellationToken ct)
    {
        var fromUtc = new DateTimeOffset(dateFrom.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toUtc = new DateTimeOffset(dateTo.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        var tickets = await _db.Set<KitchenTicket>().AsNoTracking()
            .Where(t => t.VenueId == venueId && t.Status != KitchenTicketStatus.Voided)
            .Where(t => t.FiredAt >= fromUtc && t.FiredAt <= toUtc)
            .Select(t => new { t.FiredAt, t.ReadyAt })
            .ToListAsync(ct);

        if (tickets.Count == 0)
            return new KitchenPerformanceReport(0, 0, 0, slaMinutes);

        var now = DateTimeOffset.UtcNow;
        var elapsedMinutes = tickets
            .Select(t => (t.ReadyAt ?? now).Subtract(t.FiredAt).TotalMinutes)
            .ToList();

        var lateCount = elapsedMinutes.Count(m => m > slaMinutes);

        return new KitchenPerformanceReport(
            tickets.Count,
            Math.Round(elapsedMinutes.Average(), 1),
            Math.Round(100.0 * lateCount / tickets.Count, 1),
            slaMinutes);
    }

    /// <summary>
    /// Tenant-wide, not venue-scoped — Customer (see CrmAndLoyaltyEntities.cs)
    /// isn't tied to a single venue, a chain's customer might visit
    /// any of its venues. "Repeat" means VisitCount > 1.
    ///
    /// CAVEAT WORTH KNOWING BEFORE TRUSTING THIS REPORT: VisitCount and
    /// LifetimeValue are described on the Customer entity itself as
    /// "rolling" counters, but nothing in this codebase actually
    /// updates them — Order has no CustomerId foreign key at all (only
    /// free-text CustomerName/CustomerPhone), so there's no reliable
    /// link from a completed order back to a Customer row for anything
    /// to update automatically. Whatever values these fields hold
    /// today came from wherever CustomersController's Create/Update
    /// endpoints set them (manual entry, or an external import) — this
    /// report is an honest aggregate of THAT data, not a live
    /// "customers who actually returned" signal. Wiring up automatic
    /// order-to-customer attribution is a real, separate gap this
    /// method doesn't attempt to close.
    /// </summary>
    public async Task<CustomerReport> GetCustomerReportAsync(CancellationToken ct)
    {
        var customers = await _db.Set<Customer>().AsNoTracking()
            .Select(c => new { c.VisitCount, c.LifetimeValue })
            .ToListAsync(ct);

        if (customers.Count == 0)
            return new CustomerReport(0, 0, 0, 0);

        var repeatCount = customers.Count(c => c.VisitCount > 1);

        return new CustomerReport(
            customers.Count,
            repeatCount,
            Math.Round(100.0 * repeatCount / customers.Count, 1),
            Math.Round(customers.Average(c => c.LifetimeValue), 2));
    }

    /// <summary>
    /// Compares [dateFrom, dateTo] against the immediately preceding
    /// period of the SAME length (a 7-day range compares against the
    /// 7 days before it, a 30-day range against the 30 days before
    /// that) — this is what "MoM"/"WoW" comparison actually reduces to
    /// once you pick a period; there's no separate "month mode" vs
    /// "week mode," the caller expresses that by the date range they
    /// pass in.
    /// </summary>
    public async Task<ComparisonReport> GetComparisonAsync(Guid venueId, DateOnly dateFrom, DateOnly dateTo, CancellationToken ct)
    {
        var periodLengthDays = dateTo.DayNumber - dateFrom.DayNumber + 1;
        var previousTo = dateFrom.AddDays(-1);
        var previousFrom = previousTo.AddDays(-(periodLengthDays - 1));

        var current = await GetSalesSummaryAsync(venueId, dateFrom, dateTo, ct);
        var previous = await GetSalesSummaryAsync(venueId, previousFrom, previousTo, ct);

        var changePercent = previous.Revenue > 0
            ? Math.Round((current.Revenue - previous.Revenue) / previous.Revenue * 100, 1)
            : 0;

        return new ComparisonReport(current, previous, changePercent);
    }

    /// <summary>
    /// Top-N customers by LifetimeValue — same data-freshness caveat
    /// as GetCustomerReportAsync above applies here too (these fields
    /// aren't automatically maintained by order completion — see that
    /// method's doc comment for why). This is the per-customer
    /// leaderboard version of what that method aggregates.
    /// </summary>
    public async Task<List<CustomerLtvLine>> GetCustomerLtvLeaderboardAsync(int top, CancellationToken ct)
    {
        return await _db.Set<Customer>().AsNoTracking()
            .OrderByDescending(c => c.LifetimeValue)
            .Take(Math.Clamp(top, 1, 100))
            .Select(c => new CustomerLtvLine(c.Id, c.FirstName + " " + c.LastName, c.LifetimeValue, c.VisitCount))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Closes "Inventory valuation report" — CurrentQuantity *
    /// UnitCost per item, using the "last cost" basis added in
    /// 048_menu_and_inventory_costing.sql. Same missing-cost honesty
    /// as MenuItemsController.GetCost: TotalValue only sums the items
    /// that HAVE a cost (ItemsMissingCost tells you how many were
    /// excluded), rather than treating an unknown cost as zero and
    /// understating the total silently.
    /// </summary>
    public async Task<InventoryValuationReport> GetInventoryValuationAsync(Guid venueId, CancellationToken ct)
    {
        var items = await _db.Set<InventoryItem>().AsNoTracking()
            .Where(i => i.VenueId == venueId && i.IsActive)
            .Select(i => new { i.Id, i.Name, i.CurrentQuantity, i.UnitCost })
            .ToListAsync(ct);

        var lines = items.Select(i => new InventoryValuationLine(
            i.Id, i.Name, i.CurrentQuantity, i.UnitCost, i.UnitCost is null ? null : i.CurrentQuantity * i.UnitCost.Value)).ToList();

        return new InventoryValuationReport(
            lines.Where(l => l.Value is not null).Sum(l => l.Value!.Value),
            lines.Count(l => l.Value is null),
            lines);
    }
}

using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Hotel;

public sealed class HotelPmsReportService
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly AppDbContext _db;

    public HotelPmsReportService(AppDbContext db) => _db = db;

    public async Task<object> GetOccupancyAsync(
        Guid venueId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var audits = await _db.HotelNightAudits.AsNoTracking()
            .Where(audit => audit.VenueId == venueId &&
                            audit.Status == "Closed" &&
                            audit.BusinessDate >= from &&
                            audit.BusinessDate <= to &&
                            audit.ReportSnapshotJson != null)
            .Select(audit => new { audit.BusinessDate, audit.ReportSnapshotJson })
            .ToListAsync(ct);
        var snapshots = audits.Select(item =>
                JsonSerializer.Deserialize<AuditSnapshot>(item.ReportSnapshotJson!, ReportJsonOptions))
            .Where(item => item is not null)
            .Cast<AuditSnapshot>()
            .ToArray();
        var inventoryRoomNights = snapshots.Sum(item => item.InventoryRooms);
        var occupiedRoomNights = snapshots.Sum(item => item.OccupiedRooms);
        var roomRevenue = snapshots.Sum(item => item.RevenueByDepartment
            .Where(department => department.Category == HotelChargeCategory.RoomRevenue.ToString())
            .Sum(department => department.Amount));
        return new
        {
            venueId,
            from,
            to,
            auditedBusinessDays = audits.Count,
            inventoryRoomNights,
            occupiedRoomNights,
            occupancy = inventoryRoomNights == 0
                ? 0m
                : Math.Round((decimal)occupiedRoomNights / inventoryRoomNights * 100m, 2),
            adr = occupiedRoomNights == 0 ? 0m : Math.Round(roomRevenue / occupiedRoomNights, 4),
            revPar = inventoryRoomNights == 0 ? 0m : Math.Round(roomRevenue / inventoryRoomNights, 4),
            roomRevenue
        };
    }

    public async Task<object> GetArrivalsAndDeparturesAsync(
        Guid venueId,
        DateOnly businessDate,
        CancellationToken ct)
    {
        var reservations = await _db.HotelReservations.AsNoTracking()
            .Where(item => item.VenueId == venueId &&
                           (item.CheckIn == businessDate || item.CheckOut == businessDate))
            .OrderBy(item => item.CheckIn)
            .ThenBy(item => item.CreatedAt)
            .Select(item => new
            {
                item.Id,
                item.GuestId,
                GuestFirstName = _db.HotelGuests.Where(guest => guest.Id == item.GuestId)
                    .Select(guest => guest.FirstName).FirstOrDefault(),
                GuestLastName = _db.HotelGuests.Where(guest => guest.Id == item.GuestId)
                    .Select(guest => guest.LastName).FirstOrDefault(),
                item.RoomId,
                RoomNumber = _db.HotelRooms.Where(room => room.Id == item.RoomId)
                    .Select(room => room.RoomNumber).FirstOrDefault(),
                item.CheckIn,
                item.CheckOut,
                item.Status,
                IsArrival = item.CheckIn == businessDate,
                IsDeparture = item.CheckOut == businessDate
            })
            .ToListAsync(ct);
        return new
        {
            venueId,
            businessDate,
            arrivals = reservations.Where(item => item.IsArrival).ToArray(),
            departures = reservations.Where(item => item.IsDeparture).ToArray()
        };
    }

    public async Task<IReadOnlyList<object>> GetInHouseAsync(
        Guid venueId,
        DateOnly businessDate,
        CancellationToken ct) =>
        await _db.HotelReservations.AsNoTracking()
            .Where(item => item.VenueId == venueId &&
                           item.Status == "CheckedIn" &&
                           item.CheckIn <= businessDate &&
                           item.CheckOut > businessDate)
            .OrderBy(item => item.RoomId)
            .Select(item => (object)new
            {
                item.Id,
                item.GuestId,
                GuestFirstName = _db.HotelGuests.Where(guest => guest.Id == item.GuestId)
                    .Select(guest => guest.FirstName).FirstOrDefault(),
                GuestLastName = _db.HotelGuests.Where(guest => guest.Id == item.GuestId)
                    .Select(guest => guest.LastName).FirstOrDefault(),
                item.RoomId,
                RoomNumber = _db.HotelRooms.Where(room => room.Id == item.RoomId)
                    .Select(room => room.RoomNumber).FirstOrDefault(),
                item.CheckIn,
                item.CheckOut,
                item.Adults,
                item.Children,
                item.CurrencyCode,
                item.Balance
            })
            .ToListAsync(ct);

    public async Task<IReadOnlyList<object>> GetRevenueByChargeCodeAsync(
        Guid venueId,
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken ct) =>
        await (
                from charge in _db.FolioCharges.AsNoTracking()
                join folio in _db.GuestFolios.AsNoTracking() on charge.FolioId equals folio.Id
                join reservation in _db.HotelReservations.AsNoTracking() on folio.ReservationId equals reservation.Id
                join code in _db.HotelChargeCodes.AsNoTracking() on charge.ChargeCodeId equals code.Id
                where reservation.VenueId == venueId &&
                      charge.BusinessDate >= startDate &&
                      charge.BusinessDate <= endDate &&
                      charge.VoidedAt == null
                group charge by new { code.Code, code.Name, code.Category } into chargeGroup
                orderby chargeGroup.Key.Category, chargeGroup.Key.Code
                select (object)new
                {
                    chargeGroup.Key.Code,
                    chargeGroup.Key.Name,
                    Category = chargeGroup.Key.Category.ToString(),
                    Amount = chargeGroup.Sum(charge => charge.Amount),
                    ChargeCount = chargeGroup.Count()
                })
            .ToListAsync(ct);

    public async Task<object> GetCancellationAndNoShowAsync(
        Guid venueId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var (fromUtc, toUtc) = await VenueDateRangeUtcAsync(venueId, from, to, ct);
        var reservations = await _db.HotelReservations.AsNoTracking()
            .Where(item => item.VenueId == venueId &&
                           ((item.Status == "Cancelled" &&
                             item.CancelledAt >= fromUtc && item.CancelledAt < toUtc) ||
                            (item.Status == "NoShow" &&
                             item.NoShowAt >= fromUtc && item.NoShowAt < toUtc)))
            .Select(item => new
            {
                item.Id,
                item.GuestId,
                GuestName = _db.HotelGuests.Where(guest => guest.Id == item.GuestId)
                    .Select(guest => guest.FirstName + " " + guest.LastName).FirstOrDefault(),
                item.CheckIn,
                item.CheckOut,
                item.Status,
                item.CancellationFeeAmount,
                item.CancelledAt,
                item.NoShowAt
            })
            .ToListAsync(ct);
        return new
        {
            venueId,
            from,
            to,
            cancelled = reservations.Where(item => item.Status == "Cancelled").ToArray(),
            noShows = reservations.Where(item => item.Status == "NoShow").ToArray(),
            feeTotal = reservations.Sum(item => item.CancellationFeeAmount)
        };
    }

    public async Task<IReadOnlyList<object>> GetHousekeepingProductivityAsync(
        Guid venueId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var (fromUtc, toUtc) = await VenueDateRangeUtcAsync(venueId, from, to, ct);
        var tasks = await _db.HousekeepingTasks.AsNoTracking()
            .Where(task => task.VenueId == venueId &&
                           task.CompletedAt >= fromUtc &&
                           task.CompletedAt < toUtc &&
                           task.Status == "Inspected")
            .Select(task => new { task.AssignedTo, task.StartedAt, task.CompletedAt })
            .ToListAsync(ct);
        return tasks.GroupBy(task => task.AssignedTo)
            .Select(group => (object)new
            {
                StaffMemberId = group.Key,
                CompletedTasks = group.Count(),
                AverageMinutes = group.Where(task => task.StartedAt != null && task.CompletedAt != null)
                    .Select(task => (task.CompletedAt!.Value - task.StartedAt!.Value).TotalMinutes)
                    .DefaultIfEmpty()
                    .Average()
            })
            .ToArray();
    }

    public async Task<object?> GetFlashReportAsync(
        Guid venueId,
        DateOnly businessDate,
        CancellationToken ct)
    {
        var audit = await _db.HotelNightAudits.AsNoTracking()
            .Where(item => item.VenueId == venueId &&
                           item.BusinessDate == businessDate &&
                           item.Status == "Closed")
            .Select(item => item.ReportSnapshotJson)
            .FirstOrDefaultAsync(ct);
        if (audit is null)
            return null;
        var openBalances = await _db.HotelReservations.AsNoTracking()
            .Where(item => item.VenueId == venueId && item.Status == "CheckedIn")
            .SumAsync(item => (decimal?)item.Balance, ct) ?? 0m;
        var activeHousekeeping = await _db.HousekeepingTasks.AsNoTracking()
            .CountAsync(task => task.VenueId == venueId &&
                                (task.Status == "Pending" || task.Status == "InProgress"), ct);
        return new
        {
            report = JsonSerializer.Deserialize<JsonElement>(audit),
            openInHouseBalance = openBalances,
            activeHousekeepingTasks = activeHousekeeping
        };
    }

    private sealed record AuditSnapshot(
        int InventoryRooms,
        int OccupiedRooms,
        IReadOnlyList<AuditRevenueLine> RevenueByDepartment);

    private sealed record AuditRevenueLine(string Category, decimal Amount);

    private async Task<(DateTimeOffset Start, DateTimeOffset End)> VenueDateRangeUtcAsync(
        Guid venueId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var timeZoneId = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == venueId)
            .Select(venue => venue.TimeZone)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new InvalidOperationException("Configure the venue time zone before running date-based hotel reports.");
        TimeZoneInfo timeZone;
        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            throw new InvalidOperationException($"Venue time zone '{timeZoneId}' is not recognized.");
        }
        catch (InvalidTimeZoneException)
        {
            throw new InvalidOperationException($"Venue time zone '{timeZoneId}' is invalid.");
        }
        var startLocal = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        var endLocal = DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return (
            new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(startLocal, timeZone), TimeSpan.Zero),
            new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(endLocal, timeZone), TimeSpan.Zero));
    }
}

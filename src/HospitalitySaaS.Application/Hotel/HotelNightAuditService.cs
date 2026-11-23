using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Hotel;

public sealed record HotelNightAuditOperationResult(
    bool Success,
    string? Error,
    Guid? AuditId = null,
    bool AlreadyApplied = false,
    bool NotFound = false,
    bool Invalid = false);

public sealed class HotelNightAuditService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly HotelLedgerService _ledger;

    public HotelNightAuditService(
        AppDbContext db,
        ITenantContext tenantContext,
        HotelLedgerService ledger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _ledger = ledger;
    }

    public async Task<HotelNightAuditOperationResult> CloseAsync(
        Guid venueId,
        DateOnly businessDate,
        Guid idempotencyKey,
        Guid? closedByUserId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Invalid("No tenant resolved for this request.");
        if (venueId == Guid.Empty || businessDate == DateOnly.MinValue || idempotencyKey == Guid.Empty)
            return Invalid("Venue, business date, and idempotency key are required.");
        var venue = await _db.Venues.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == venueId, ct);
        if (venue is null)
            return NotFound("Hotel venue not found.");
        var localDate = VenueLocalDate(venue.TimeZone);
        if (localDate.Error is not null)
            return Conflict(localDate.Error);
        if (businessDate > localDate.Date)
            return Invalid("A future business date cannot be closed.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var lockedVenue = await _db.Venues
            .FromSqlInterpolated($"SELECT * FROM venues WHERE id = {venueId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (lockedVenue is null)
            return NotFound("Hotel venue not found.");
        var audit = await _db.HotelNightAudits
            .FromSqlInterpolated($"""
                SELECT * FROM night_audits
                WHERE venue_id = {venueId} AND business_date = {businessDate}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(ct);
        if (audit?.Status == "Closed")
            return Conflict("This business date is already closed and cannot be audited again.");
        if (audit is not null && audit.Status != "Open")
            return Conflict($"The existing night audit is in status {audit.Status} and cannot be closed again.");
        if (audit is null)
        {
            audit = new HotelNightAudit
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                VenueId = venueId,
                BusinessDate = businessDate,
                Status = "Open"
            };
            _db.HotelNightAudits.Add(audit);
            await _db.SaveChangesAsync(ct);
        }

        var pendingArrivals = await _db.HotelReservations
            .FromSqlInterpolated($"""
                SELECT * FROM hotel_reservations
                WHERE venue_id = {venueId}
                  AND check_in = {businessDate}
                  AND status = 'Reserved'
                FOR UPDATE
                """)
            .ToListAsync(ct);
        if (pendingArrivals.Count > 0)
            return Conflict($"Resolve or cancel all {pendingArrivals.Count} pending arrival(s) before closing the business date.");

        var inHouse = await _db.HotelReservations
            .FromSqlInterpolated($"""
                SELECT * FROM hotel_reservations
                WHERE venue_id = {venueId}
                  AND status = 'CheckedIn'
                  AND check_in <= {businessDate}
                  AND check_out > {businessDate}
                FOR UPDATE
                """)
            .ToListAsync(ct);
        var roomRevenueCodes = await _db.HotelChargeCodes.AsNoTracking()
            .Where(code => code.VenueId == venueId &&
                           code.IsActive &&
                           code.Category == HotelChargeCategory.RoomRevenue)
            .ToListAsync(ct);
        if (inHouse.Count > 0 && roomRevenueCodes.Count != 1)
            return Conflict("Configure exactly one active room-revenue charge code before running night audit.");

        var effectiveRules = await (
                from rule in _db.HotelChargeRules.AsNoTracking()
                join code in _db.HotelChargeCodes.AsNoTracking() on rule.ChargeCodeId equals code.Id
                where rule.VenueId == venueId &&
                      rule.IsActive &&
                      rule.EffectiveFrom <= businessDate &&
                      (rule.EffectiveTo == null || rule.EffectiveTo >= businessDate) &&
                      code.IsActive
                orderby rule.Sequence, rule.Id
                select new { Rule = rule, Code = code })
            .ToListAsync(ct);
        if (effectiveRules.Any(item =>
                item.Rule.RuleType == HotelChargeRuleType.Tax && item.Code.Category != HotelChargeCategory.Tax ||
                item.Rule.RuleType == HotelChargeRuleType.ServiceCharge &&
                item.Code.Category != HotelChargeCategory.ServiceCharge))
            return Conflict("An effective tax or service-charge rule has a mismatched charge-code category.");

        var existingCharge = await _db.FolioCharges.AsNoTracking()
            .AnyAsync(charge => charge.BusinessDate == businessDate &&
                                charge.ChargeType != "CancellationFee" &&
                                charge.ChargeType != "NoShowFee" &&
                                _db.GuestFolios.Any(folio => folio.Id == charge.FolioId &&
                                    _db.HotelReservations.Any(reservation => reservation.Id == folio.ReservationId &&
                                        reservation.VenueId == venueId)), ct);
        if (existingCharge)
            return Conflict("Room charges already exist for this business date; reconcile the existing folio postings before auditing.");

        var plans = new List<ReservationPosting>();
        foreach (var reservation in inHouse)
        {
            var nightlyRate = ReadNightlyRate(reservation.RateSnapshotJson, businessDate);
            if (nightlyRate is null || nightlyRate <= 0)
                return Conflict($"Reservation {reservation.Id} has no valid nightly rate snapshot for this business date.");
            var precision = await _db.IsoCurrencies.AsNoTracking()
                .Where(currency => currency.Code == reservation.CurrencyCode)
                .Select(currency => currency.MinorUnits)
                .FirstOrDefaultAsync(ct);
            if (!int.TryParse(precision, out var decimalPlaces) || decimalPlaces is < 0 or > 4)
                return Conflict($"Currency precision is not configured for {reservation.CurrencyCode}.");

            var roomAmount = RoundMoney(nightlyRate.Value, decimalPlaces);
            var ruleCharges = new List<PlannedCharge>();
            foreach (var rule in effectiveRules)
            {
                var basis = rule.Rule.CalculationBasis == HotelChargeCalculationBasis.RoomRevenue
                    ? roomAmount
                    : roomAmount + ruleCharges.Sum(charge => charge.Amount);
                var amount = rule.Rule.CalculationType == HotelChargeCalculationType.FixedPerNight
                    ? rule.Rule.Rate
                    : rule.Rule.IsInclusive
                        ? basis * rule.Rule.Rate / (100m + rule.Rule.Rate)
                        : basis * rule.Rule.Rate / 100m;
                amount = RoundMoney(amount, decimalPlaces);
                if (amount > 0)
                    ruleCharges.Add(new PlannedCharge(rule.Code, amount));
            }

            var inclusiveTotal = ruleCharges
                .Where(charge => effectiveRules.Any(rule =>
                    rule.Code.Id == charge.Code.Id && rule.Rule.IsInclusive))
                .Sum(charge => charge.Amount);
            if (inclusiveTotal > roomAmount)
                return Conflict($"Inclusive taxes and service charges exceed the room rate for reservation {reservation.Id}.");

            var charges = new List<PlannedCharge>
            {
                new(roomRevenueCodes.Single(), roomAmount - inclusiveTotal)
            };
            charges.AddRange(ruleCharges);
            charges.RemoveAll(charge => charge.Amount <= 0);
            if (charges.Count == 0)
                return Conflict($"Reservation {reservation.Id} has no positive room or tax charge to post.");
            plans.Add(new ReservationPosting(reservation, charges));
        }

        var totalRevenue = plans.SelectMany(plan => plan.Charges).Sum(charge => charge.Amount);
        Guid? journalEntryId = null;
        if (totalRevenue > 0)
        {
            var receivable = await _db.ChartOfAccounts.AsNoTracking()
                .FirstOrDefaultAsync(account => account.Code == "HOTEL-AR" &&
                    (account.VenueId == null || account.VenueId == venueId) &&
                    account.IsActive && account.AccountType == "Asset" &&
                    account.NormalBalance == "Debit", ct);
            if (receivable is null)
                return Conflict("Configure an active debit-normal Asset account with code HOTEL-AR before running night audit.");

            var lines = new List<JournalLineRequest>
            {
                new(receivable.Id, totalRevenue, 0m, "Hotel room and statutory charges")
            };
            lines.AddRange(plans.SelectMany(plan => plan.Charges)
                .GroupBy(charge => charge.Code.GlAccountId)
                .Select(group => new JournalLineRequest(
                    group.Key, 0m, group.Sum(charge => charge.Amount), "Hotel night audit revenue")));

            var journal = await _ledger.PostJournalAsync(
                venueId,
                businessDate,
                idempotencyKey,
                "hotel_night_audit",
                audit.Id,
                $"Hotel night audit {businessDate:yyyy-MM-dd}",
                lines,
                ct);
            if (!journal.Success || journal.Id is null)
                return Conflict(journal.Error ?? "Night-audit journal could not be posted to Finance.");
            journalEntryId = journal.Id.Value;

            foreach (var plan in plans)
            {
                var folio = await _db.GuestFolios
                    .FirstOrDefaultAsync(item => item.ReservationId == plan.Reservation.Id && item.Status == "Open", ct);
                if (folio is null)
                    return Conflict($"Reservation {plan.Reservation.Id} has no open folio.");
                var window = await _db.HotelFolioWindows
                    .FirstOrDefaultAsync(item => item.FolioId == folio.Id && item.WindowNumber == 1 &&
                                                 item.Status == "Open", ct);
                if (window is null)
                    return Conflict($"Reservation {plan.Reservation.Id} has no open primary folio window.");

                foreach (var charge in plan.Charges)
                {
                    var chargeKey = StableChargeKey(idempotencyKey, plan.Reservation.Id, charge.Code.Id);
                    _db.FolioCharges.Add(new FolioCharge
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        FolioId = folio.Id,
                        FolioWindowId = window.Id,
                        ChargeCodeId = charge.Code.Id,
                        JournalEntryId = journalEntryId,
                        IdempotencyKey = chargeKey,
                        BusinessDate = businessDate,
                        Description = charge.Code.Name,
                        ChargeType = charge.Code.Category.ToString(),
                        Amount = charge.Amount,
                        PostedAt = DateTimeOffset.UtcNow
                    });
                    folio.Balance += charge.Amount;
                    plan.Reservation.Balance += charge.Amount;
                }
            }
        }

        var inventoryCount = await _db.HotelRooms.AsNoTracking()
            .CountAsync(room => room.VenueId == venueId && room.Status != "OutOfService", ct);
        var roomRevenue = plans.SelectMany(plan => plan.Charges)
            .Where(charge => charge.Code.Category == HotelChargeCategory.RoomRevenue)
            .Sum(charge => charge.Amount);
        var revenueByDepartment = plans.SelectMany(plan => plan.Charges)
            .GroupBy(charge => new { charge.Code.Code, charge.Code.Name, Category = charge.Code.Category.ToString() })
            .Select(group => new
            {
                group.Key.Code,
                group.Key.Name,
                group.Key.Category,
                Amount = group.Sum(charge => charge.Amount)
            })
            .OrderBy(item => item.Category)
            .ThenBy(item => item.Code)
            .ToArray();
        var paymentTotals = await (
                from payment in _db.FolioPayments.AsNoTracking()
                join entry in _db.JournalEntries.AsNoTracking() on payment.JournalEntryId equals entry.Id
                join folio in _db.GuestFolios.AsNoTracking() on payment.FolioId equals folio.Id
                join reservation in _db.HotelReservations.AsNoTracking() on folio.ReservationId equals reservation.Id
                where reservation.VenueId == venueId && entry.JournalDate == businessDate &&
                      payment.Status == "Posted" && !payment.IsDeposit
                group payment by payment.PaymentMethod into paymentGroup
                select new { Method = paymentGroup.Key, Amount = paymentGroup.Sum(payment => payment.Amount) })
            .ToArrayAsync(ct);
        var report = JsonSerializer.Serialize(new
        {
            venueId,
            businessDate,
            inventoryRooms = inventoryCount,
            occupiedRooms = inHouse.Count,
            occupancy = inventoryCount == 0 ? 0m : Math.Round((decimal)inHouse.Count / inventoryCount * 100m, 2),
            adr = inHouse.Count == 0 ? 0m : Math.Round(roomRevenue / inHouse.Count, 4),
            revPar = inventoryCount == 0 ? 0m : Math.Round(roomRevenue / inventoryCount, 4),
            arrivals = await _db.HotelReservations.CountAsync(item =>
                item.VenueId == venueId && item.CheckIn == businessDate &&
                (item.Status == "CheckedIn" || item.Status == "CheckedOut"), ct),
            departures = await _db.HotelReservations.CountAsync(item =>
                item.VenueId == venueId && item.CheckOut == businessDate &&
                item.Status == "CheckedOut", ct),
            revenueByDepartment,
            paymentTotals,
            cityLedgerTotal = 0m,
            totalRevenue
        });

        audit.Status = "Closed";
        audit.JournalEntryId = journalEntryId;
        audit.ReportSnapshotJson = report;
        audit.ClosedAt = DateTimeOffset.UtcNow;
        audit.ClosedByUserId = closedByUserId;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(audit.Id);
    }

    private static decimal? ReadNightlyRate(string? snapshotJson, DateOnly businessDate)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson))
            return null;
        try
        {
            using var document = JsonDocument.Parse(snapshotJson);
            if (!document.RootElement.TryGetProperty("nightlyRates", out var rates) ||
                rates.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var rate in rates.EnumerateArray())
            {
                var hasDate = rate.TryGetProperty("businessDate", out var date) ||
                              rate.TryGetProperty("BusinessDate", out date);
                var hasAmount = rate.TryGetProperty("amount", out var amount) ||
                                rate.TryGetProperty("Amount", out amount);
                if (hasDate &&
                    date.TryGetDateTime(out var parsedDateTime) &&
                    DateOnly.FromDateTime(parsedDateTime) == businessDate &&
                    hasAmount && amount.TryGetDecimal(out var value))
                    return value;
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return null;
    }

    private static decimal RoundMoney(decimal value, int decimalPlaces) =>
        Math.Round(value, decimalPlaces, MidpointRounding.AwayFromZero);

    private static Guid StableChargeKey(Guid auditKey, Guid reservationId, Guid chargeCodeId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{auditKey:N}:{reservationId:N}:{chargeCodeId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static (DateOnly Date, string? Error) VenueLocalDate(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return (default, "Configure the venue time zone before running night audit.");
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime), null);
        }
        catch (TimeZoneNotFoundException)
        {
            return (default, $"Venue time zone '{timeZoneId}' is not recognized.");
        }
        catch (InvalidTimeZoneException)
        {
            return (default, $"Venue time zone '{timeZoneId}' is invalid.");
        }
    }

    private sealed record PlannedCharge(HotelChargeCode Code, decimal Amount);
    private sealed record ReservationPosting(HotelReservation Reservation, List<PlannedCharge> Charges);

    private static HotelNightAuditOperationResult Success(Guid id, bool alreadyApplied = false) =>
        new(true, null, id, alreadyApplied);
    private static HotelNightAuditOperationResult Invalid(string error) =>
        new(false, error, Invalid: true);
    private static HotelNightAuditOperationResult NotFound(string error) =>
        new(false, error, NotFound: true);
    private static HotelNightAuditOperationResult Conflict(string error) => new(false, error);
}

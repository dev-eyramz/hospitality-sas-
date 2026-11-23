using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Hotel;

public sealed record CreateHotelReservationGroupRequest(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid? OrganizerGuestId,
    string Code,
    string Name);

public sealed class HotelReservationGroupService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public HotelReservationGroupService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<HotelPmsOperationResult> CreateAsync(
        CreateHotelReservationGroupRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Invalid("No tenant resolved for this request.");
        var code = request.Code?.Trim().ToUpperInvariant() ?? string.Empty;
        var name = request.Name?.Trim() ?? string.Empty;
        if (request.IdempotencyKey == Guid.Empty || request.VenueId == Guid.Empty ||
            code.Length is < 1 or > 40 || name.Length is < 1 or > 160)
            return Invalid("Group code, name, venue, or idempotency key is invalid.");
        if (!await _db.Venues.AnyAsync(venue => venue.Id == request.VenueId, ct))
            return NotFound("Venue not found in this tenant.");
        if (request.OrganizerGuestId is Guid organizerId &&
            !await _db.HotelGuests.AnyAsync(guest =>
                guest.Id == organizerId && guest.MergedIntoGuestId == null, ct))
            return NotFound("Active group organizer guest not found in this tenant.");

        var requestHash = ComputeHash(request.VenueId, request.OrganizerGuestId, code, name);
        var existing = await _db.HotelReservationGroups.AsNoTracking()
            .FirstOrDefaultAsync(group => group.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == requestHash
                ? Success(existing.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different reservation-group details.");

        var group = new HotelReservationGroup
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            OrganizerGuestId = request.OrganizerGuestId,
            Code = code,
            Name = name,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = requestHash,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.HotelReservationGroups.Add(group);
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(group.Id);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            _db.Entry(group).State = EntityState.Detached;
            existing = await _db.HotelReservationGroups.AsNoTracking()
                .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
            if (existing is not null)
                return existing.RequestHash == requestHash
                    ? Success(existing.Id, alreadyApplied: true)
                    : Conflict("This idempotency key was already used with different reservation-group details.");
            return Conflict("A group with this code already exists at the venue.");
        }
    }

    private static string ComputeHash(Guid venueId, Guid? organizerGuestId, string code, string name)
    {
        var payload = JsonSerializer.Serialize(new { venueId, organizerGuestId, code, name });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static HotelPmsOperationResult Success(Guid id, bool alreadyApplied = false) =>
        new(true, null, id, alreadyApplied);

    private static HotelPmsOperationResult Invalid(string message) =>
        new(false, message, Invalid: true);

    private static HotelPmsOperationResult NotFound(string message) =>
        new(false, message, NotFound: true);

    private static HotelPmsOperationResult Conflict(string message) =>
        new(false, message);
}

using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Hotel;

internal static class HotelVenueTimeZoneResolver
{
    public static async Task<(TimeZoneInfo? TimeZone, string? Error)> ResolveAsync(
        AppDbContext db,
        Guid venueId,
        CancellationToken ct)
    {
        var settings = await (
            from venue in db.Venues.AsNoTracking()
            join tenant in db.Tenants.AsNoTracking() on venue.TenantId equals tenant.Id
            where venue.Id == venueId
            select new { VenueTimeZone = venue.TimeZone, TenantTimeZone = tenant.TimeZone })
            .FirstOrDefaultAsync(ct);

        if (settings is null)
            return (null, "Venue not found.");

        var timeZoneId = string.IsNullOrWhiteSpace(settings.VenueTimeZone)
            ? settings.TenantTimeZone
            : settings.VenueTimeZone;
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return (null, "Configure a time zone for this venue or its tenant.");

        try
        {
            return (TimeZoneInfo.FindSystemTimeZoneById(timeZoneId), null);
        }
        catch (TimeZoneNotFoundException)
        {
            return (null, $"Venue or tenant time zone '{timeZoneId}' is not recognized.");
        }
        catch (InvalidTimeZoneException)
        {
            return (null, $"Venue or tenant time zone '{timeZoneId}' is invalid.");
        }
    }
}

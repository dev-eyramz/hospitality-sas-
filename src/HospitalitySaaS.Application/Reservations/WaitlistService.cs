using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Reservations;

public record JoinWaitlistRequest(Guid VenueId, string CustomerName, string? CustomerPhone, int PartySize, int? QuotedWaitMinutes);
public record WaitlistOperationResult(bool Success, string? Error, Guid? WaitlistEntryId = null);

public class WaitlistService
{
    private static readonly Dictionary<WaitlistStatus, WaitlistStatus[]> ValidTransitions = new()
    {
        [WaitlistStatus.Waiting] = new[] { WaitlistStatus.Notified, WaitlistStatus.Cancelled, WaitlistStatus.Expired },
        [WaitlistStatus.Notified] = new[] { WaitlistStatus.Seated, WaitlistStatus.Cancelled, WaitlistStatus.Expired },
        [WaitlistStatus.Seated] = Array.Empty<WaitlistStatus>(),
        [WaitlistStatus.Cancelled] = Array.Empty<WaitlistStatus>(),
        [WaitlistStatus.Expired] = Array.Empty<WaitlistStatus>(),
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public WaitlistService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<WaitlistOperationResult> JoinAsync(JoinWaitlistRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new WaitlistOperationResult(false, "No tenant resolved for this request.");

        var entry = new WaitlistEntry
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = request.VenueId,
            CustomerName = request.CustomerName,
            CustomerPhone = request.CustomerPhone,
            PartySize = request.PartySize,
            QuotedWaitMinutes = request.QuotedWaitMinutes,
            Status = WaitlistStatus.Waiting,
            JoinedAt = DateTimeOffset.UtcNow
        };

        _db.Set<WaitlistEntry>().Add(entry);
        await _db.SaveChangesAsync(ct);

        return new WaitlistOperationResult(true, null, entry.Id);
    }

    /// <summary>
    /// "We called their name / texted them." Publishes an outbox event
    /// so the configured email provider can deliver that — this method itself doesn't send
    /// anything, it records that notification should happen.
    /// </summary>
    public async Task<WaitlistOperationResult> NotifyAsync(Guid entryId, CancellationToken ct)
    {
        var entry = await _db.Set<WaitlistEntry>().FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
            return new WaitlistOperationResult(false, "Waitlist entry not found.");

        if (!ValidTransitions.TryGetValue(entry.Status, out var allowed) || !allowed.Contains(WaitlistStatus.Notified))
            return new WaitlistOperationResult(false, $"Cannot notify an entry in status {entry.Status}.");

        entry.Status = WaitlistStatus.Notified;
        entry.NotifiedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(entry.TenantId, "Waitlist.Notified", new
        {
            WaitlistEntryId = entry.Id,
            entry.CustomerName,
            CustomerEmail = string.Empty,
            entry.CustomerPhone
        });

        await _db.SaveChangesAsync(ct);
        return new WaitlistOperationResult(true, null, entry.Id);
    }

    public async Task<WaitlistOperationResult> SeatAsync(Guid entryId, Guid diningTableId, CancellationToken ct)
    {
        var entry = await _db.Set<WaitlistEntry>().FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
            return new WaitlistOperationResult(false, "Waitlist entry not found.");

        if (!ValidTransitions.TryGetValue(entry.Status, out var allowed) || !allowed.Contains(WaitlistStatus.Seated))
            return new WaitlistOperationResult(false, $"Cannot seat an entry in status {entry.Status}.");

        var tableRows = await _db.Set<DiningTable>()
            .Where(t => t.Id == diningTableId && t.VenueId == entry.VenueId && t.Status == TableStatus.Available)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TableStatus.Occupied), ct);

        if (tableRows == 0)
            return new WaitlistOperationResult(false, "Table is not available.");

        entry.Status = WaitlistStatus.Seated;
        entry.DiningTableId = diningTableId;
        entry.SeatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
        return new WaitlistOperationResult(true, null, entry.Id);
    }

    public async Task<WaitlistOperationResult> CancelAsync(Guid entryId, CancellationToken ct)
    {
        var entry = await _db.Set<WaitlistEntry>().FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
            return new WaitlistOperationResult(false, "Waitlist entry not found.");

        if (!ValidTransitions.TryGetValue(entry.Status, out var allowed) || !allowed.Contains(WaitlistStatus.Cancelled))
            return new WaitlistOperationResult(false, $"Cannot cancel an entry in status {entry.Status}.");

        entry.Status = WaitlistStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return new WaitlistOperationResult(true, null, entry.Id);
    }
}

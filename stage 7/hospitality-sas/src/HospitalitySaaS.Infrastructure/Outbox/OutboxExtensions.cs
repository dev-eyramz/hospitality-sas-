using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;

namespace HospitalitySaaS.Infrastructure.Outbox;

public static class OutboxExtensions
{
    /// <summary>
    /// Stages an outbox event on the SAME DbContext as the business
    /// write it accompanies, so both are persisted (or rolled back)
    /// together by the caller's single SaveChangesAsync — this is what
    /// makes it "transactional": there is no window where the business
    /// row exists but the event doesn't, or vice versa.
    /// </summary>
    public static void PublishOutboxEvent<T>(this AppDbContext db, Guid tenantId, string eventType, T payload)
    {
        db.Set<OutboxEvent>().Add(new OutboxEvent
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            EventType = eventType,
            Payload = JsonSerializer.Serialize(payload),
            CreatedAt = DateTimeOffset.UtcNow
        });
    }
}

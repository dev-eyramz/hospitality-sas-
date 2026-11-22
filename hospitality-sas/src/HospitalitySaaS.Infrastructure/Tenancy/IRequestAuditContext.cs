namespace HospitalitySaaS.Infrastructure.Tenancy;

/// <summary>
/// Scoped-per-request holder for audit metadata, populated in two
/// stages by two different middleware because they run at different
/// points in the pipeline:
///   1. CorrelationMiddleware sets correlation/request id, client IP,
///      and device info EARLY, before tenant resolution — available
///      for every request, authenticated or not.
///   2. AuthContextMiddleware sets ActorUserId AFTER UseAuthentication()
///      runs, since it comes from validated JWT claims that don't
///      exist until then. Null for anonymous requests (login, health).
///
/// Read by TenantSessionCommandInterceptor to set the
/// app.correlation_id / app.request_id / app.current_ip /
/// app.device_info / app.current_user_id session GUCs that
/// write_audit_log() reads (see migrations 013 and this round's auth
/// work). This closes the actor_user_id gap flagged as open since
/// round 3.
/// </summary>
public interface IRequestAuditContext
{
    Guid CorrelationId { get; }
    Guid RequestId { get; }
    string? ClientIp { get; }
    string? DeviceInfo { get; }
    Guid? ActorUserId { get; }
    void Set(Guid correlationId, Guid requestId, string? clientIp, string? deviceInfo);
    void SetActorUserId(Guid userId);
}

public class RequestAuditContext : IRequestAuditContext
{
    public Guid CorrelationId { get; private set; }
    public Guid RequestId { get; private set; }
    public string? ClientIp { get; private set; }
    public string? DeviceInfo { get; private set; }
    public Guid? ActorUserId { get; private set; }

    public void Set(Guid correlationId, Guid requestId, string? clientIp, string? deviceInfo)
    {
        CorrelationId = correlationId;
        RequestId = requestId;
        ClientIp = clientIp;
        DeviceInfo = deviceInfo;
    }

    public void SetActorUserId(Guid userId)
    {
        ActorUserId = userId;
    }
}

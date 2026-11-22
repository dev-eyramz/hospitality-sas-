namespace HospitalitySaaS.Infrastructure.Tenancy;

/// <summary>
/// Scoped-per-request holder for the resolved tenant. Populated once,
/// early, by TenantResolutionMiddleware. Every downstream service
/// (DbContext, handlers, controllers) reads from this — nothing ever
/// accepts a tenant id from the client directly.
/// </summary>
public interface ITenantContext
{
    Guid? TenantId { get; }
    string? Subdomain { get; }
    void Set(Guid tenantId, string subdomain);
}

public class TenantContext : ITenantContext
{
    public Guid? TenantId { get; private set; }
    public string? Subdomain { get; private set; }

    public void Set(Guid tenantId, string subdomain)
    {
        TenantId = tenantId;
        Subdomain = subdomain;
    }
}

using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Application.Staff;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record TenantSummaryDto(
    Guid Id, string Name, string Subdomain, string Status, string PlanTier,
    string? VenueTypeDefault, int VenueCount, int StaffCount, DateTimeOffset CreatedAt);

public record TenantDetailDto(
    Guid Id, string Name, string Subdomain, string Status, string PlanTier,
    string? BillingEmail, int? MaxVenues, int? MaxStaff, string? VenueTypeDefault,
    DateTimeOffset CreatedAt);

public record OnboardTenantRequest(
    string TenantName, string Subdomain, string? VenueTypeDefault, string PlanTier,
    string OwnerEmail, string OwnerPassword,
    string FirstVenueName, string FirstVenueType,
    string? CountryCode, string CurrencyCode, string TimeZone);

public record OnboardTenantResult(bool Success, string? Error, Guid? TenantId, Guid? OwnerUserId, Guid? VenueId);

public record UpdateTenantRequest(string? Name, string? PlanTier, string? BillingEmail, string? VenueTypeDefault, int? MaxVenues, int? MaxStaff);

public record TenantUsageDto(
    Guid TenantId, int VenueCount, int? MaxVenues, int StaffCount, int? MaxStaff,
    int OrdersLast30Days, DateTimeOffset AsOf);

public record FeatureFlagDto(string FeatureKey, bool Enabled, DateTimeOffset UpdatedAt);

/// <summary>
/// Everything a platform admin does to a tenant on the tenant's
/// behalf runs OUTSIDE that tenant's normal request path — there's no
/// subdomain, so ITenantContext starts this request at TenantId=null
/// (see TenantResolutionMiddleware's exempt-path list). Reads of
/// `tenants` itself are fine as-is (that table was never RLS-scoped —
/// see 001_extensions_and_tenants.sql). But WRITES to tenant-scoped
/// tables (venues, user_accounts) go through RLS policies whose
/// WITH CHECK clauses require tenant_id = current_tenant_id(), and
/// current_tenant_id() is NULL here by default — those inserts would
/// be silently rejected by Postgres, not just EF's query filter.
///
/// So for the one operation that needs to write into a specific
/// tenant's scoped tables (onboarding: first venue + owner user),
/// this service deliberately calls ITenantContext.Set(...) to scope
/// itself to that tenant for the rest of THIS request only —
/// ITenantContext is a scoped (per-request) service, so this has no
/// effect outside the current HTTP request and is never reused across
/// requests or cached. Every other method here only reads/writes
/// tenants and tenant_feature_flags, neither of which is RLS-scoped,
/// so no impersonation is needed for them.
/// </summary>
public class PlatformAdminTenantService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly PlatformAdminAuditLogger _auditLogger;

    public PlatformAdminTenantService(AppDbContext db, ITenantContext tenantContext, PlatformAdminAuditLogger auditLogger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _auditLogger = auditLogger;
    }

    public async Task<List<TenantSummaryDto>> ListAsync(CancellationToken ct)
    {
        // Venue/staff counts computed with explicit tenant_id joins
        // rather than navigation properties — Tenant isn't
        // IMustHaveTenant, but Venue/StaffMember are, and their global
        // query filter reads ITenantContext.TenantId (null here), so
        // a navigation-property Include would silently return zero
        // children for every tenant. Raw grouped subqueries bypass
        // that filter deliberately (this IS the cross-tenant admin
        // view) — the same reason PlatformAdminOnly gates this whole
        // controller instead of relying on the filter to protect it.
        var venueCounts = await _db.Venues.IgnoreQueryFilters()
            .GroupBy(v => v.TenantId)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);

        var staffCounts = await _db.StaffMembers.IgnoreQueryFilters()
            .GroupBy(s => s.TenantId)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);

        var tenants = await _db.Tenants.AsNoTracking()
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(ct);

        return tenants.Select(t => new TenantSummaryDto(
            t.Id, t.Name, t.Subdomain, t.Status, t.PlanTier, t.VenueTypeDefault,
            venueCounts.GetValueOrDefault(t.Id), staffCounts.GetValueOrDefault(t.Id), t.CreatedAt)).ToList();
    }

    public async Task<TenantDetailDto?> GetAsync(Guid tenantId, CancellationToken ct)
    {
        var t = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == tenantId, ct);
        if (t is null) return null;
        return new TenantDetailDto(t.Id, t.Name, t.Subdomain, t.Status, t.PlanTier, t.BillingEmail, t.MaxVenues, t.MaxStaff, t.VenueTypeDefault, t.CreatedAt);
    }

    /// <summary>
    /// The multi-step onboarding wizard from the audit: creates the
    /// tenant, its first venue, and an Owner account in one call. Not
    /// wrapped in an explicit BeginTransaction — TenantSessionCommandInterceptor's
    /// doc comment explains why per-command SET LOCAL already gives
    /// each SaveChangesAsync atomicity; if any step here needs to be
    /// rolled back together with the others, that's a genuine gap this
    /// round doesn't close (worth an explicit transaction wrapping all
    /// three SaveChangesAsync calls in a hardening pass).
    /// </summary>
    public async Task<OnboardTenantResult> OnboardAsync(Guid actorAdminId, OnboardTenantRequest request, CancellationToken ct)
    {
        var subdomainTaken = await _db.Tenants.AsNoTracking().AnyAsync(t => t.Subdomain == request.Subdomain, ct);
        if (subdomainTaken)
            return new OnboardTenantResult(false, $"Subdomain '{request.Subdomain}' is already in use.", null, null, null);

        if (request.VenueTypeDefault is not null && !Enum.TryParse<VenueType>(request.VenueTypeDefault, true, out _))
            return new OnboardTenantResult(false, $"Unknown venue type '{request.VenueTypeDefault}'.", null, null, null);
        if (!Enum.TryParse<VenueType>(request.FirstVenueType, true, out var firstVenueType))
            return new OnboardTenantResult(false, $"Unknown venue type '{request.FirstVenueType}'.", null, null, null);

        var planTier = request.PlanTier?.Trim() ?? string.Empty;
        if (planTier.Length == 0 || !await _db.PlatformSubscriptionPlans.AsNoTracking()
                .AnyAsync(plan => plan.PlanKey == planTier && plan.IsActive, ct))
            return new OnboardTenantResult(false, "Select an active subscription plan.", null, null, null);

        var currencyCode = request.CurrencyCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (currencyCode.Length != 3 || !await _db.IsoCurrencies.AsNoTracking()
                .AnyAsync(currency => currency.Code == currencyCode, ct))
            return new OnboardTenantResult(false, "Select a supported currency.", null, null, null);

        var countryCode = NormalizeOperatingJurisdictionCode(request.CountryCode);
        if (countryCode is null)
            return new OnboardTenantResult(false, "Select a valid operating jurisdiction using an ISO 3166-1 alpha-2 country code.", null, null, null);

        var timeZone = request.TimeZone?.Trim() ?? string.Empty;
        if (timeZone.Length == 0)
            return new OnboardTenantResult(false, "Time zone is required.", null, null, null);
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (TimeZoneNotFoundException)
        {
            return new OnboardTenantResult(false, "Select a valid IANA time zone.", null, null, null);
        }
        catch (InvalidTimeZoneException)
        {
            return new OnboardTenantResult(false, "Select a valid IANA time zone.", null, null, null);
        }

        var tenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = request.TenantName,
            Subdomain = request.Subdomain,
            VenueTypeDefault = request.VenueTypeDefault,
            PlanTier = planTier,
            CountryCode = countryCode,
            CurrencyCode = currencyCode,
            TimeZone = timeZone,
            Status = "active",
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.Tenants.Add(tenant);
        await _db.SaveChangesAsync(ct); // tenants isn't RLS-scoped — no impersonation needed for this insert.

        // From here on, scope this request to the new tenant so the
        // RLS WITH CHECK on venues/user_accounts passes — see class
        // doc comment. Everything downstream in this request (the
        // rest of this method) now behaves as if it were an ordinary
        // request against this tenant's subdomain.
        ((TenantContext)_tenantContext).Set(tenant.Id, tenant.Subdomain);

        var venue = new Venue
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = request.FirstVenueName,
            VenueType = firstVenueType,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.Venues.Add(venue);
        var owner = new UserAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Email = request.OwnerEmail,
            Role = UserRole.Owner,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        owner.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.OwnerPassword);
        _db.UserAccounts.Add(owner);
        _db.TenantOperationalRoles.AddRange(OperationalRoleDefaults.Standard.Select(role =>
            new TenantOperationalRole
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                RoleKey = role.Key,
                Name = role.Name,
                IsCustom = false,
                CreatedAt = DateTimeOffset.UtcNow
            }));

        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenants", tenant.Id, "INSERT", tenant.Id,
            newData: new
            {
                tenant.Id,
                tenant.Name,
                tenant.Subdomain,
                tenant.PlanTier,
                OwnerEmail = request.OwnerEmail,
                VenueId = venue.Id
            }, ct);

        return new OnboardTenantResult(true, null, tenant.Id, owner.Id, venue.Id);
    }

    internal static string? NormalizeOperatingJurisdictionCode(string? countryCode)
    {
        var normalized = countryCode?.Trim().ToUpperInvariant();
        return normalized is { Length: 2 } && normalized.All(char.IsAsciiLetter)
            ? normalized
            : null;
    }

    public async Task<bool> UpdateAsync(Guid actorAdminId, Guid tenantId, UpdateTenantRequest request, CancellationToken ct)
    {
        var tenant = await _db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return false;

        if (request.Name is not null) tenant.Name = request.Name;
        if (request.PlanTier is not null) tenant.PlanTier = request.PlanTier;
        if (request.BillingEmail is not null) tenant.BillingEmail = request.BillingEmail;
        if (request.VenueTypeDefault is not null) tenant.VenueTypeDefault = request.VenueTypeDefault;
        if (request.MaxVenues is not null) tenant.MaxVenues = request.MaxVenues;
        if (request.MaxStaff is not null) tenant.MaxStaff = request.MaxStaff;

        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenants", tenant.Id, "UPDATE", tenant.Id,
            newData: new { tenant.Id, tenant.Name, tenant.PlanTier, tenant.BillingEmail, tenant.VenueTypeDefault, tenant.MaxVenues, tenant.MaxStaff }, ct);

        return true;
    }

    /// <summary>
    /// Subdomain changes go through this dedicated method (not the
    /// general Update above) because it's the one field
    /// TenantResolutionMiddleware caches for up to 30s
    /// (see ResolveTenantAsync) — worth its own audit trail entry and
    /// its own explicit uniqueness error rather than being buried in
    /// a generic PATCH.
    /// </summary>
    public async Task<(bool Success, string? Error)> ChangeSubdomainAsync(Guid actorAdminId, Guid tenantId, string newSubdomain, CancellationToken ct)
    {
        var taken = await _db.Tenants.AsNoTracking().AnyAsync(t => t.Subdomain == newSubdomain && t.Id != tenantId, ct);
        if (taken)
            return (false, $"Subdomain '{newSubdomain}' is already in use.");

        var tenant = await _db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null)
            return (false, "Tenant not found.");

        var oldSubdomain = tenant.Subdomain;
        tenant.Subdomain = newSubdomain;
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenants", tenant.Id, "UPDATE", tenant.Id,
            newData: new { tenant.Id, OldSubdomain = oldSubdomain, NewSubdomain = newSubdomain }, ct);

        return (true, null);
        // NOTE: the old subdomain stays live in TenantResolutionMiddleware's
        // IMemoryCache for up to 30s after this commits (see that
        // class's cache-ttl comment) — acceptable staleness for a
        // rare admin action, not eliminated here.
    }

    public async Task<bool> SetStatusAsync(Guid actorAdminId, Guid tenantId, string status, CancellationToken ct)
    {
        if (status is not ("active" or "suspended" or "offboarded" or "maintenance"))
            throw new ArgumentException($"Unknown status '{status}'.");

        var tenant = await _db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return false;

        var oldStatus = tenant.Status;
        tenant.Status = status;
        await _db.SaveChangesAsync(ct);

        // The single most operationally important audit entry this
        // controller produces — "who suspended tenant X and when" is
        // exactly the question a support/billing dispute needs
        // answered, and before this round there was no record of it
        // anywhere.
        await _auditLogger.LogAsync(actorAdminId, "tenants", tenant.Id, "UPDATE", tenant.Id,
            newData: new { tenant.Id, OldStatus = oldStatus, NewStatus = status }, ct);

        return true;
    }

    public async Task<TenantUsageDto?> GetUsageAsync(Guid tenantId, CancellationToken ct)
    {
        var tenant = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return null;

        var venueCount = await _db.Venues.IgnoreQueryFilters().CountAsync(v => v.TenantId == tenantId, ct);
        var staffCount = await _db.StaffMembers.IgnoreQueryFilters().CountAsync(s => s.TenantId == tenantId, ct);
        var since = DateTimeOffset.UtcNow.AddDays(-30);
        var orderCount = await _db.Orders.IgnoreQueryFilters()
            .CountAsync(o => o.TenantId == tenantId && o.PlacedAt >= since, ct);

        return new TenantUsageDto(tenantId, venueCount, tenant.MaxVenues, staffCount, tenant.MaxStaff, orderCount, DateTimeOffset.UtcNow);
    }

    public async Task<List<FeatureFlagDto>> GetFeatureFlagsAsync(Guid tenantId, CancellationToken ct)
    {
        return await _db.TenantFeatureFlags.AsNoTracking()
            .Where(f => f.TenantId == tenantId)
            .OrderBy(f => f.FeatureKey)
            .Select(f => new FeatureFlagDto(f.FeatureKey, f.Enabled, f.UpdatedAt))
            .ToListAsync(ct);
    }

    public async Task SetFeatureFlagAsync(Guid actorAdminId, Guid tenantId, string featureKey, bool enabled, CancellationToken ct)
    {
        var flag = await _db.TenantFeatureFlags.FirstOrDefaultAsync(f => f.TenantId == tenantId && f.FeatureKey == featureKey, ct);
        if (flag is null)
        {
            _db.TenantFeatureFlags.Add(new TenantFeatureFlag
            {
                TenantId = tenantId,
                FeatureKey = featureKey,
                Enabled = enabled,
                UpdatedAt = DateTimeOffset.UtcNow
            });
        }
        else
        {
            flag.Enabled = enabled;
            flag.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "tenant_feature_flags", null, "UPDATE", tenantId,
            newData: new { TenantId = tenantId, FeatureKey = featureKey, Enabled = enabled }, ct);
    }

    /// <summary>
    /// Read side of the audit trail written by PlatformAdminAuditLogger —
    /// "who did what to which tenant, and when." Always filtered to
    /// actor_type='platform_admin': this is the platform-owner back
    /// office's own action log, not a general cross-tenant audit-log
    /// viewer. That general viewer now exists separately —
    /// AuditLogsController — for ordinary tenant-scoped audit rows
    /// (actor_type='tenant_user'); this method stays platform-admin-only
    /// on purpose, since a platform admin's own actions and a tenant's
    /// internal audit trail have different access-control needs (see
    /// AuditLogsController's doc comment for that one's tenant-scoping
    /// requirement).
    /// </summary>
    public async Task<List<PlatformAdminAuditEntryDto>> GetAuditLogAsync(Guid? tenantId, int limit, CancellationToken ct)
    {
        var query = _db.AuditLogs.AsNoTracking().Where(a => a.ActorType == "platform_admin");
        if (tenantId is not null)
            query = query.Where(a => a.TenantId == tenantId);

        return await query
            .OrderByDescending(a => a.OccurredAt)
            .Take(Math.Clamp(limit, 1, 500))
            .Select(a => new PlatformAdminAuditEntryDto(a.Id, a.TenantId, a.TableName, a.RowId, a.Operation, a.ActorUserId, a.NewData, a.OccurredAt))
            .ToListAsync(ct);
    }
}

public record PlatformAdminAuditEntryDto(
    long Id, Guid? TenantId, string TableName, Guid? RowId, string Operation,
    Guid? ActorAdminId, string? NewData, DateTimeOffset OccurredAt);

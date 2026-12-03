using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/platform-admin/search")]
[Authorize(Policy = "PlatformAdminAccess")]
public sealed class PlatformAdminSearchController : ControllerBase
{
    private const int MaxResultsPerCategory = 5;
    private readonly AppDbContext _db;

    public PlatformAdminSearchController(AppDbContext db) => _db = db;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<GlobalSearchResult>>> Search(
        [FromQuery] string? q,
        CancellationToken ct)
    {
        var term = q?.Trim();
        if (string.IsNullOrEmpty(term) || term.Length < 2)
            return BadRequest(new { error = "Enter at least 2 characters to search." });
        if (term.Length > 100)
            return BadRequest(new { error = "Search text must be 100 characters or fewer." });

        var pattern = $"%{term}%";
        var results = new List<GlobalSearchResult>();

        var tenants = await _db.Tenants.AsNoTracking()
            .Where(item =>
                EF.Functions.ILike(item.Name, pattern)
                || EF.Functions.ILike(item.Subdomain, pattern)
                || item.BillingEmail != null && EF.Functions.ILike(item.BillingEmail, pattern)
                || EF.Functions.ILike(item.PlanTier, pattern)
                || EF.Functions.ILike(item.Status, pattern))
            .OrderBy(item => item.Name)
            .Take(MaxResultsPerCategory)
            .Select(item => new GlobalSearchResult(
                "Tenants", item.Name, $"{item.Subdomain} · {item.Status} · {item.PlanTier}", "/admin/tenants"))
            .ToListAsync(ct);
        results.AddRange(tenants);

        var admins = await _db.PlatformAdmins.AsNoTracking()
            .Where(item =>
                EF.Functions.ILike(item.Email, pattern)
                || EF.Functions.ILike(item.Role, pattern))
            .OrderBy(item => item.Email)
            .Take(MaxResultsPerCategory)
            .Select(item => new GlobalSearchResult(
                "Platform admins", item.Email, item.Role + (item.IsActive ? " · Active" : " · Inactive"), "/admin/admins"))
            .ToListAsync(ct);
        results.AddRange(admins);

        var subscriptions = await (
                from subscription in _db.TenantSubscriptions.AsNoTracking()
                join tenant in _db.Tenants.AsNoTracking() on subscription.TenantId equals tenant.Id
                where EF.Functions.ILike(subscription.Status, pattern)
                    || EF.Functions.ILike(subscription.BillingCycle, pattern)
                    || subscription.LastPaymentReference != null
                        && EF.Functions.ILike(subscription.LastPaymentReference, pattern)
                orderby subscription.UpdatedAt descending
                select new GlobalSearchResult(
                    "Subscriptions",
                    tenant.Name,
                    $"{subscription.Status} · {subscription.BillingCycle} · {subscription.Currency}",
                    "/admin/billing"))
            .Take(MaxResultsPerCategory)
            .ToListAsync(ct);
        results.AddRange(subscriptions);

        var auditEvents = await _db.AuditLogs.AsNoTracking()
            .Where(item =>
                item.ActorType == "platform_admin"
                && (EF.Functions.ILike(item.TableName, pattern)
                    || EF.Functions.ILike(item.Operation, pattern)))
            .OrderByDescending(item => item.OccurredAt)
            .Take(MaxResultsPerCategory)
            .Select(item => new GlobalSearchResult(
                "Platform audit", item.Operation + " " + item.TableName, item.OccurredAt.ToString(), "/admin/audit-log"))
            .ToListAsync(ct);
        results.AddRange(auditEvents);

        return Ok(results.OrderBy(result => result.Category).ThenBy(result => result.Title).ToList());
    }
}

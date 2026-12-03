using System.Security.Claims;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Tenant-admin visibility/control for storefront customer operational data.
/// Customer-facing endpoints remain in Storefront* controllers (Customer JWT).
/// These endpoints give Owner/Manager tenant admins read/control surfaces for
/// orders, templates, team invites, members, meal orders, summary, and invoices.
/// </summary>
[ApiController]
[Route("api/v1/storefront/admin")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("storefront_online_ordering")]
public sealed class StorefrontAdminController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public StorefrontAdminController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    private Guid TenantId => _tenantContext.TenantId ?? throw new InvalidOperationException("Tenant not resolved.");

    [HttpGet("accounts")]
    public async Task<IActionResult> ListAccounts(
        [FromQuery] string? entityType,
        [FromQuery] string? status,
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        var query = _db.CustomerAccounts.AsNoTracking().Where(a => a.TenantId == TenantId);
        if (!string.IsNullOrWhiteSpace(entityType) && Enum.TryParse<CustomerEntityType>(entityType, true, out var et))
            query = query.Where(a => a.EntityType == et);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<CustomerAccountStatus>(status, true, out var st))
            query = query.Where(a => a.Status == st);

        var rows = await query
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new
            {
                a.Id,
                EntityType = a.EntityType.ToString(),
                TeamKind = a.TeamKind == null ? null : a.TeamKind.ToString(),
                a.Email,
                a.Phone,
                a.FirstName,
                a.LastName,
                a.TeamName,
                a.AdminName,
                a.TeamRole,
                a.ContractEntityId,
                Status = a.Status.ToString(),
                a.IsActive,
                a.CreatedAt,
                a.ApprovedAt
            })
            .ToPagedResultAsync(page, ct);
        return Ok(rows);
    }

    [HttpGet("accounts/{accountId:guid}/orders")]
    public async Task<IActionResult> ListCustomerOrders(Guid accountId, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var accountExists = await _db.CustomerAccounts.AsNoTracking()
            .AnyAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (!accountExists) return NotFound(new { error = "Customer account not found." });

        var rows = await _db.Set<Order>().AsNoTracking()
            .Where(o => o.CustomerAccountId == accountId && o.TenantId == TenantId)
            .OrderByDescending(o => o.PlacedAt)
            .Select(o => new
            {
                o.Id, o.OrderNumber, o.VenueId,
                Status = o.Status.ToString(),
                FulfillmentType = o.FulfillmentType.ToString(),
                o.PlacedAt, o.ReadyAt, o.CompletedAt, o.Total,
                PaymentStatus = o.PaymentStatus.ToString()
            })
            .ToPagedResultAsync(page, ct);
        return Ok(rows);
    }

    [HttpGet("accounts/{accountId:guid}/templates")]
    public async Task<IActionResult> ListCustomerTemplates(Guid accountId, CancellationToken ct)
    {
        var accountExists = await _db.CustomerAccounts.AsNoTracking()
            .AnyAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (!accountExists) return NotFound(new { error = "Customer account not found." });

        var rows = await _db.CustomerRecurringOrderTemplates.AsNoTracking()
            .Where(t => t.CustomerAccountId == accountId && t.TenantId == TenantId)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new
            {
                t.Id, t.CustomerAccountId, t.VenueId, t.Name,
                FulfillmentType = t.FulfillmentType.ToString(),
                t.ActiveDays, t.IsActive, t.LastPlacedAt, t.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("teams/{accountId:guid}/invites")]
    public async Task<IActionResult> ListTeamInvites(Guid accountId, CancellationToken ct)
    {
        var team = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (team is null) return NotFound(new { error = "Customer account not found." });
        if (team.ContractEntityId is null) return Ok(Array.Empty<object>());

        var rows = await _db.TeamMemberInvites.AsNoTracking()
            .Where(i => i.TenantId == TenantId && i.ContractEntityId == team.ContractEntityId)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new
            {
                i.Id, i.ContractEntityId, i.CreatedByAccountId, i.Label, i.InvitedEmail,
                i.ExpiresAt, i.MaxUses, i.CurrentUses, i.IsActive, i.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("teams/{accountId:guid}/members")]
    public async Task<IActionResult> ListTeamMembers(Guid accountId, CancellationToken ct)
    {
        var team = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (team is null) return NotFound(new { error = "Customer account not found." });
        if (team.ContractEntityId is null) return Ok(Array.Empty<object>());

        var rows = await _db.CustomerAccounts.AsNoTracking()
            .Where(a => a.TenantId == TenantId && a.ContractEntityId == team.ContractEntityId)
            .OrderByDescending(a => a.TeamRole == "Admin").ThenBy(a => a.LastName).ThenBy(a => a.FirstName)
            .Select(a => new
            {
                AccountId = a.Id, a.Email, a.FirstName, a.LastName, a.TeamRole,
                Status = a.Status.ToString(), a.IsActive, a.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("teams/{accountId:guid}/meal-orders")]
    public async Task<IActionResult> ListTeamMealOrders(Guid accountId, [FromQuery] DateOnly? date, CancellationToken ct)
    {
        var team = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (team is null) return NotFound(new { error = "Customer account not found." });
        if (team.ContractEntityId is null) return Ok(Array.Empty<object>());

        var query = _db.MealOrders.AsNoTracking()
            .Where(o => o.TenantId == TenantId && o.ContractEntityId == team.ContractEntityId);
        if (date.HasValue) query = query.Where(o => o.MealDate == date.Value);

        var rows = await query
            .OrderByDescending(o => o.MealDate).ThenBy(o => o.MealType)
            .Select(o => new
            {
                o.Id, o.ContractEntityId, MemberId = o.MemberId, o.MealDate, o.MealType,
                o.MenuItemName, o.MenuItemId, o.Quantity, Status = o.Status.ToString(), o.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("teams/{accountId:guid}/summary")]
    public async Task<IActionResult> GetTeamSummary(Guid accountId, CancellationToken ct)
    {
        var team = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (team is null) return NotFound(new { error = "Customer account not found." });
        if (team.ContractEntityId is null) return NotFound(new { error = "Account is not linked to a team/entity." });

        var entityId = team.ContractEntityId.Value;
        var members = await _db.EntityMembers.CountAsync(m => m.ContractEntityId == entityId && m.IsActive, ct);
        var upcoming = await _db.MealOrders.CountAsync(o => o.ContractEntityId == entityId && o.MealDate >= DateOnly.FromDateTime(DateTime.UtcNow), ct);
        var balance = await _db.CreditLedger.AsNoTracking()
            .Where(l => l.ContractEntityId == entityId)
            .OrderByDescending(l => l.CreatedAt)
            .Select(l => (decimal?)l.RunningBalance)
            .FirstOrDefaultAsync(ct) ?? 0m;
        var entity = await _db.ContractEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId, ct);

        return Ok(new
        {
            accountId = team.Id,
            contractEntityId = entityId,
            entityName = entity?.Name,
            entityStatus = entity?.Status.ToString(),
            activeMembers = members,
            upcomingMealOrders = upcoming,
            creditBalance = balance
        });
    }

    [HttpGet("teams/{accountId:guid}/invoices")]
    public async Task<IActionResult> ListTeamInvoices(Guid accountId, CancellationToken ct)
    {
        var team = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (team is null) return NotFound(new { error = "Customer account not found." });
        if (team.ContractEntityId is null) return Ok(Array.Empty<object>());

        var rows = await _db.EntityInvoices.AsNoTracking()
            .Where(i => i.TenantId == TenantId && i.ContractEntityId == team.ContractEntityId)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new
            {
                i.Id, i.InvoiceNumber, i.Amount, i.Currency, Status = i.Status.ToString(),
                i.DueDate, i.PeriodFrom, i.PeriodTo, i.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("teams/{accountId:guid}/members/{memberAccountId:guid}/suspend")]
    public async Task<IActionResult> SuspendMember(Guid accountId, Guid memberAccountId, CancellationToken ct)
    {
        var result = await SetMemberActiveAsync(accountId, memberAccountId, false, ct);
        return result is null ? NoContent() : result;
    }

    [HttpPost("teams/{accountId:guid}/members/{memberAccountId:guid}/reactivate")]
    public async Task<IActionResult> ReactivateMember(Guid accountId, Guid memberAccountId, CancellationToken ct)
    {
        var result = await SetMemberActiveAsync(accountId, memberAccountId, true, ct);
        return result is null ? NoContent() : result;
    }

    [HttpDelete("teams/{accountId:guid}/invites/{inviteId:guid}")]
    public async Task<IActionResult> RevokeInvite(Guid accountId, Guid inviteId, CancellationToken ct)
    {
        var team = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (team is null) return NotFound(new { error = "Customer account not found." });
        if (team.ContractEntityId is null) return BadRequest(new { error = "Account is not linked to a team/entity." });

        var invite = await _db.TeamMemberInvites.FirstOrDefaultAsync(
            i => i.Id == inviteId && i.TenantId == TenantId && i.ContractEntityId == team.ContractEntityId, ct);
        if (invite is null) return NotFound(new { error = "Invite not found." });
        if (!invite.IsActive) return NoContent();

        invite.IsActive = false;
        invite.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task<IActionResult?> SetMemberActiveAsync(Guid adminAccountId, Guid targetAccountId, bool active, CancellationToken ct)
    {
        var admin = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == adminAccountId && a.TenantId == TenantId, ct);
        if (admin is null) return NotFound(new { error = "Team account not found." });
        if (admin.ContractEntityId is null) return BadRequest(new { error = "Account is not linked to a team/entity." });

        var target = await _db.CustomerAccounts.FirstOrDefaultAsync(a =>
            a.Id == targetAccountId && a.TenantId == TenantId && a.ContractEntityId == admin.ContractEntityId, ct);
        if (target is null) return NotFound(new { error = "Team member not found." });
        if (string.Equals(target.TeamRole, "Admin", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Team admin account cannot be suspended/reactivated here." });

        target.IsActive = active;
        target.UpdatedAt = DateTimeOffset.UtcNow;
        if (target.EntityMemberId.HasValue)
        {
            var member = await _db.EntityMembers.FirstOrDefaultAsync(
                m => m.Id == target.EntityMemberId.Value && m.ContractEntityId == admin.ContractEntityId, ct);
            if (member is not null) member.IsActive = active;
        }
        if (!active)
        {
            var now = DateTimeOffset.UtcNow;
            await _db.CustomerRefreshTokens.Where(t => t.CustomerAccountId == target.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        }
        await _db.SaveChangesAsync(ct);
        return null;
    }
}

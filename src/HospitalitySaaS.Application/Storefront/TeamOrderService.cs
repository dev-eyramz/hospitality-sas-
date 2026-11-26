using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Storefront;

public record TeamMealOrderRequest(DateOnly MealDate, string MealType, string MenuItemName, Guid? MenuItemId, int Quantity);
public record TeamSummaryDto(
    string TeamName, string BillingMode, string Currency, decimal CreditBalance,
    int ActiveMembers, int UpcomingOrders, List<TeamLedgerDto> RecentLedger);
public record TeamLedgerDto(DateTimeOffset At, string Type, decimal Amount, decimal RunningBalance, string? Description);
public record TeamInvoiceDto(Guid Id, string InvoiceNumber, decimal Amount, string Currency, string Status, DateOnly? DueDate, DateOnly? PeriodFrom, DateOnly? PeriodTo);
public record TeamResult<T>(bool Success, string? Error, T? Value);

/// <summary>
/// Storefront ordering + administration for Team accounts (Institution or
/// Group). Thin wrapper over the root project's meal-booking services —
/// MealOrderService does the actual placement (cut-off rule, one order per
/// member per date+meal, prepaid credit deduction and ledger) so team
/// orders behave exactly like orders placed through the existing meal
/// portal.
///
/// What this layer adds is the identity and authorization the anonymous
/// meal portal lacks:
///  - The member is ALWAYS the caller's own EntityMember (taken from the
///    authenticated account, never from the request), so one member can't
///    order as another.
///  - The menu item must come from a PUBLISHED schedule for that date and
///    meal type; names/ids/prices from the client are not trusted.
///  - Cancelling checks the order belongs to the caller (or the caller is
///    their team's admin) and is still before the order's cut-off,
///    because MealOrderService.CancelOrderAsync itself performs no
///    ownership checks.
///  - Multi-write admin operations use one ExecuteUpdate per statement
///    inside a transaction (each statement carries its own RLS session
///    setup), not a batched SaveChanges.
/// </summary>
public class TeamOrderService
{
    private const int MaxDaysAhead = 60;

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly MealOrderService _mealOrders;
    private readonly MealPlanScheduleService _schedules;

    public TeamOrderService(AppDbContext db, ITenantContext tenantContext, MealOrderService mealOrders, MealPlanScheduleService schedules)
    {
        _db = db;
        _tenantContext = tenantContext;
        _mealOrders = mealOrders;
        _schedules = schedules;
    }

    private Guid TenantId => _tenantContext.TenantId
        ?? throw new InvalidOperationException("No tenant resolved for this request.");

    private record Caller(CustomerAccount Account, Guid EntityId, Guid MemberId, ContractEntity Entity)
    {
        public bool IsAdmin => Account.TeamRole == "Admin";
    }

    /// Approved, active Team account whose member record and contract entity are also active.
    private async Task<Caller?> LoadCallerAsync(Guid accountId, CancellationToken ct)
    {
        var account = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (account is null || account.EntityType != CustomerEntityType.Team) return null;
        if (account.Status != CustomerAccountStatus.Approved || !account.IsActive) return null;
        if (account.ContractEntityId is null || account.EntityMemberId is null) return null;

        var entity = await _db.ContractEntities.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == account.ContractEntityId && e.TenantId == TenantId && e.Status == "ACTIVE", ct);
        if (entity is null) return null;

        var memberActive = await _db.EntityMembers.AsNoTracking()
            .AnyAsync(m => m.Id == account.EntityMemberId && m.ContractEntityId == entity.Id && m.IsActive, ct);
        return memberActive ? new Caller(account, entity.Id, account.EntityMemberId.Value, entity) : null;
    }

    private const string NotATeamMember = "This action is only available to active team accounts.";
    private const string AdminOnly = "Only the team administrator can do this.";

    // ---- ordering -------------------------------------------------------

    public async Task<TeamResult<List<MealPlanScheduleService.ScheduleDto>>> GetMenuAsync(
        Guid accountId, DateOnly date, string? mealType, CancellationToken ct)
    {
        if (await LoadCallerAsync(accountId, ct) is null) return new(false, NotATeamMember, null);
        return new(true, null, await _schedules.GetAvailableAsync(TenantId, date, mealType, ct));
    }

    public async Task<TeamResult<MealOrderService.MealOrderDto>> PlaceOrderAsync(
        Guid accountId, TeamMealOrderRequest req, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(accountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (caller.Entity.BillingMode == BillingMode.PayAsYouEat)
            return new(false, "Pay-as-you-eat ordering is not available yet. Use Prepaid or Postpaid billing.", null);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (req.MealDate < today || req.MealDate > today.AddDays(MaxDaysAhead))
            return new(false, $"Pick a date within the next {MaxDaysAhead} days.", null);
        if (req.Quantity < 1 || req.Quantity > 20)
            return new(false, "Quantity must be between 1 and 20.", null);

        // Resolve the item from what the tenant actually published for that day.
        var available = await _schedules.GetAvailableAsync(TenantId, req.MealDate, req.MealType, ct);
        var item = available.SelectMany(s => s.MenuItems ?? new List<ScheduleMenuItem>())
            .FirstOrDefault(i => req.MenuItemId.HasValue
                ? i.MenuItemId == req.MenuItemId
                : string.Equals(i.Name, req.MenuItemName, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return new(false, "That item isn't on the menu for the selected day and meal.", null);
        if (item.Price < 0)
            return new(false, "That menu item has an invalid price. Contact the venue.", null);

        try
        {
            var order = await _mealOrders.PlaceOrderAsync(caller.EntityId,
                new MealOrderService.PlaceOrderRequest(caller.MemberId, req.MealDate, req.MealType,
                    item.Name, item.MenuItemId, req.Quantity), ct);
            return new(true, null, order);
        }
        catch (InvalidOperationException ex)
        {
            // MealOrderService signals rule violations (cut-off passed, duplicate, ...) this way.
            return new(false, ex.Message, null);
        }
    }

    /// <param name="wholeTeam">Admin only: every member's orders instead of just the caller's.</param>
    public async Task<TeamResult<List<MealOrderService.MealOrderDto>>> ListOrdersAsync(
        Guid accountId, bool wholeTeam, DateOnly? date, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(accountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (wholeTeam && !caller.IsAdmin) return new(false, AdminOnly, null);

        var orders = await _mealOrders.ListOrdersAsync(caller.EntityId, date, null, ct);
        if (!wholeTeam) orders = orders.Where(o => o.MemberId == caller.MemberId).ToList();
        return new(true, null, orders);
    }

    public async Task<TeamResult<bool>> CancelOrderAsync(Guid accountId, Guid orderId, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(accountId, ct);
        if (caller is null) return new(false, NotATeamMember, false);

        var order = await _db.MealOrders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == orderId && o.TenantId == TenantId && o.ContractEntityId == caller.EntityId, ct);
        // Same answer for "not found" and "someone else's" — no probing for ids.
        if (order is null || (order.MemberId != caller.MemberId && !caller.IsAdmin))
            return new(false, "Order not found.", false);

        if (order.Status is not ("PENDING" or "CONFIRMED"))
            return new(false, "This order can no longer be cancelled.", false);
        if (order.CutoffTime is { } cutoff && DateTimeOffset.UtcNow > cutoff)
            return new(false, "The cut-off for this order has passed.", false);

        var ok = await _mealOrders.CancelOrderAsync(orderId, "Cancelled by customer via storefront", ct);
        return ok ? new(true, null, true) : new(false, "This order can no longer be cancelled.", false);
    }

    // ---- administration ---------------------------------------------------

    public async Task<TeamResult<TeamSummaryDto>> GetSummaryAsync(Guid accountId, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(accountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (!caller.IsAdmin) return new(false, AdminOnly, null);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var members = await _db.EntityMembers.CountAsync(m => m.ContractEntityId == caller.EntityId && m.IsActive, ct);
        var upcoming = await _db.MealOrders.CountAsync(o => o.ContractEntityId == caller.EntityId
            && o.MealDate >= today && o.Status != "CANCELLED", ct);
        var ledger = await _db.CreditLedger.AsNoTracking()
            .Where(l => l.ContractEntityId == caller.EntityId && l.TenantId == TenantId)
            .OrderByDescending(l => l.CreatedAt).Take(10)
            .Select(l => new TeamLedgerDto(l.CreatedAt, l.TransactionType, l.Amount, l.RunningBalance, l.Description))
            .ToListAsync(ct);

        var e = caller.Entity;
        return new(true, null, new TeamSummaryDto(e.Name, e.BillingMode.ToString(), e.Currency, e.CreditBalance, members, upcoming, ledger));
    }

    public async Task<TeamResult<List<TeamInvoiceDto>>> ListInvoicesAsync(Guid accountId, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(accountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (!caller.IsAdmin) return new(false, AdminOnly, null);

        var rows = await _db.EntityInvoices.AsNoTracking()
            .Where(i => i.ContractEntityId == caller.EntityId && i.TenantId == TenantId)
            .OrderByDescending(i => i.CreatedAt).Take(50)
            .Select(i => new TeamInvoiceDto(i.Id, i.InvoiceNumber, i.Amount, i.Currency, i.Status, i.DueDate, i.PeriodFrom, i.PeriodTo))
            .ToListAsync(ct);
        return new(true, null, rows);
    }

    /// <summary>Suspend or reactivate a team Member (never an Admin, never yourself).</summary>
    public async Task<TeamResult<bool>> SetMemberActiveAsync(Guid adminAccountId, Guid targetAccountId, bool active, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(adminAccountId, ct);
        if (caller is null) return new(false, NotATeamMember, false);
        if (!caller.IsAdmin) return new(false, AdminOnly, false);
        if (targetAccountId == adminAccountId) return new(false, "You can't change your own access.", false);

        var target = await _db.CustomerAccounts.AsNoTracking().FirstOrDefaultAsync(a =>
            a.Id == targetAccountId && a.TenantId == TenantId && a.ContractEntityId == caller.EntityId, ct);
        if (target is null) return new(false, "Member not found.", false);
        if (target.TeamRole != "Member") return new(false, "Administrators can't be suspended here.", false);

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            await _db.CustomerAccounts.Where(a => a.Id == target.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsActive, active).SetProperty(a => a.UpdatedAt, now), ct);
            if (target.EntityMemberId is { } memberId)
                await _db.EntityMembers.Where(m => m.Id == memberId && m.ContractEntityId == caller.EntityId)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsActive, active).SetProperty(m => m.UpdatedAt, now), ct);
            if (!active)
                // Sign them out everywhere; access tokens lapse on their own short expiry.
                await _db.CustomerRefreshTokens.Where(t => t.CustomerAccountId == target.Id && t.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            await tx.CommitAsync(ct);
            return new(true, null, true);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }
}

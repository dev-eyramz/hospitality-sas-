using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Storefront;

public record TeamMealOrderInput(DateOnly MealDate, string MealType, string MenuItemName, Guid? MenuItemId, int Quantity);
public record TeamSummaryDto(
    string TeamName, string BillingMode, string Currency, decimal CreditBalance,
    decimal GroupBudget, decimal AllocatedMemberBudget, bool AllocationsConfigured,
    int ActiveMembers, int UpcomingOrders, List<TeamLedgerDto> RecentLedger);
public record TeamLedgerDto(DateTimeOffset At, string Type, decimal Amount, decimal RunningBalance, string? Description);
public record TeamInvoiceDto(Guid Id, string InvoiceNumber, decimal Amount, string Currency, string Status, DateOnly? DueDate, DateOnly? PeriodFrom, DateOnly? PeriodTo);
public record TeamResult<T>(bool Success, string? Error, T? Value);
public record TeamMemberBudgetAllocation(Guid AccountId, decimal Budget, int MealCountLimit, string AllowancePeriod);
public record SaveTeamBudgetAllocationsRequest(List<TeamMemberBudgetAllocation> Allocations);
public record TeamMemberAllocationDto(
    Guid AccountId, Guid MemberId, string Email, string Name, bool IsActive,
    decimal? Budget, int? MealCountLimit, string? AllowancePeriod);
public record TeamBudgetAllocationsDto(
    decimal GroupBudget, decimal AllocatedBudget, string Currency, bool IsConfigured,
    List<TeamMemberAllocationDto> Members);
public record TeamOrderRequestDto(
    Guid Id, Guid MemberId, string MemberName, string MemberEmail,
    DateOnly MealDate, string MealType, string MenuItemName, int Quantity,
    decimal UnitPrice, decimal TotalPrice, string Status, DateTimeOffset CreatedAt);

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

    public async Task<TeamResult<TeamOrderRequestDto>> PlaceOrderAsync(
        Guid accountId, TeamMealOrderInput req, CancellationToken ct)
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

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {TenantId} AND id = {caller.EntityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (entity is null || entity.Status != "ACTIVE")
            return new(false, "This group contract is not active.", null);
        var cutoff = req.MealDate.ToDateTime(TimeOnly.MinValue)
            .AddDays(-1).AddHours(24 - entity.CutoffHoursBefore);
        if (DateTime.UtcNow > cutoff)
            return new(false, "The cut-off for this meal has passed.", null);

        var member = await _db.EntityMembers.FirstOrDefaultAsync(m =>
            m.Id == caller.MemberId && m.ContractEntityId == entity.Id && m.TenantId == TenantId && m.IsActive, ct);
        if (member?.PersonalAllowanceAmount is null || member.PersonalMealCountLimit is null
            || member.PersonalAllowancePeriod is null)
            return new(false, "Your administrator has not assigned your meal budget and meal-count limit yet.", null);

        var activeMembers = await (
            from memberRecord in _db.EntityMembers
            join memberAccount in _db.CustomerAccounts on memberRecord.Id equals memberAccount.EntityMemberId
            where memberRecord.ContractEntityId == entity.Id && memberRecord.IsActive
                && memberAccount.ContractEntityId == entity.Id
                && memberAccount.TenantId == TenantId
                && memberAccount.TeamRole == "Member" && memberAccount.IsActive
            select new { memberRecord.PersonalAllowanceAmount, memberRecord.PersonalMealCountLimit, memberRecord.PersonalAllowancePeriod })
            .ToListAsync(ct);
        var memberAllocations = activeMembers.Sum(m => m.PersonalAllowanceAmount ?? 0m);
        if (memberAllocations != entity.CreditLimit || activeMembers.Any(m =>
                m.PersonalAllowanceAmount is null || m.PersonalMealCountLimit is null || m.PersonalAllowancePeriod is null))
            return new(false, "Member budget allocations must add up to the group's total budget before ordering.", null);

        var (periodStart, periodEnd) = GetAllowanceRange(req.MealDate, member.PersonalAllowancePeriod.Value);
        var alreadyOrdered = await _db.MealOrders
            .Where(o => o.ContractEntityId == entity.Id && o.MemberId == member.Id
                && o.MealDate >= periodStart && o.MealDate < periodEnd && o.Status != "CANCELLED")
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Sum(o => o.Quantity), Spend = g.Sum(o => o.TotalPrice) })
            .FirstOrDefaultAsync(ct);
        var pending = await _db.TeamMealOrderRequests
            .Where(r => r.ContractEntityId == entity.Id && r.MemberId == member.Id
                && r.MealDate >= periodStart && r.MealDate < periodEnd && r.Status == "AWAITING_APPROVAL")
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Sum(r => r.Quantity), Spend = g.Sum(r => r.TotalPrice) })
            .FirstOrDefaultAsync(ct);

        if (await _db.MealOrders.AnyAsync(o => o.MemberId == member.Id && o.MealDate == req.MealDate
                && o.MealType == req.MealType && o.Status != "CANCELLED", ct)
            || await _db.TeamMealOrderRequests.AnyAsync(r => r.MemberId == member.Id
                && r.MealDate == req.MealDate && r.MealType == req.MealType
                && r.Status == "AWAITING_APPROVAL", ct))
            return new(false, "You already have an order or request for this date and meal.", null);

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
        var total = item.Price * req.Quantity;
        var usedCount = (alreadyOrdered?.Count ?? 0) + (pending?.Count ?? 0);
        var usedBudget = (alreadyOrdered?.Spend ?? 0m) + (pending?.Spend ?? 0m);
        if (usedCount + req.Quantity > member.PersonalMealCountLimit.Value)
            return new(false, "This request would exceed your meal-count allocation for the period.", null);
        if (usedBudget + total > member.PersonalAllowanceAmount.Value)
            return new(false, "This request would exceed your meal-budget allocation for the period.", null);

        var orderRequest = new TeamMealOrderRequest
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            ContractEntityId = entity.Id,
            MemberId = member.Id,
            RequestedByAccountId = caller.Account.Id,
            MealDate = req.MealDate,
            MealType = req.MealType,
            MenuItemId = item.MenuItemId,
            MenuItemName = item.Name,
            Quantity = req.Quantity,
            UnitPrice = item.Price,
            TotalPrice = total,
            Status = "AWAITING_APPROVAL",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.TeamMealOrderRequests.Add(orderRequest);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(true, null, ToRequestDto(orderRequest, $"{member.FirstName} {member.LastName}", caller.Account.Email));
    }

    public async Task<TeamResult<TeamBudgetAllocationsDto>> GetBudgetAllocationsAsync(Guid adminAccountId, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(adminAccountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (!caller.IsAdmin) return new(false, AdminOnly, null);

        var members = await (
            from member in _db.EntityMembers.AsNoTracking()
            join account in _db.CustomerAccounts.AsNoTracking()
                on member.Id equals account.EntityMemberId
            where member.ContractEntityId == caller.EntityId
                && member.TenantId == TenantId
                && account.ContractEntityId == caller.EntityId
                && account.TenantId == TenantId
                && account.TeamRole == "Member"
            orderby member.FirstName, member.LastName
            select new TeamMemberAllocationDto(
                account.Id, member.Id, account.Email,
                (member.FirstName + " " + member.LastName).Trim(), member.IsActive && account.IsActive,
                member.PersonalAllowanceAmount, member.PersonalMealCountLimit,
                member.PersonalAllowancePeriod.HasValue ? member.PersonalAllowancePeriod.Value.ToString().ToUpperInvariant() : null))
            .ToListAsync(ct);
        var allocated = members.Where(m => m.IsActive).Sum(m => m.Budget ?? 0m);
        var configured = members.Where(m => m.IsActive).All(m =>
            m.Budget.HasValue && m.MealCountLimit.HasValue && m.AllowancePeriod is not null);
        return new(true, null, new TeamBudgetAllocationsDto(
            caller.Entity.CreditLimit, allocated, caller.Entity.Currency,
            configured && allocated == caller.Entity.CreditLimit && members.Any(m => m.IsActive), members));
    }

    public async Task<TeamResult<TeamBudgetAllocationsDto>> SaveBudgetAllocationsAsync(
        Guid adminAccountId, SaveTeamBudgetAllocationsRequest request, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(adminAccountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (!caller.IsAdmin) return new(false, AdminOnly, null);
        if (request is null || request.Allocations is null)
            return new(false, "Add at least one active member allocation.", null);
        var validationError = ValidateBudgetAllocations(caller.Entity.CreditLimit, request.Allocations);
        if (validationError is not null)
            return new(false, validationError.Replace("{currency}", caller.Entity.Currency, StringComparison.Ordinal), null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {TenantId} AND id = {caller.EntityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (entity is null || entity.CreditLimit <= 0)
            return new(false, "The tenant must set a positive total group budget before member allocations can be saved.", null);
        validationError = ValidateBudgetAllocations(entity.CreditLimit, request.Allocations);
        if (validationError is not null)
            return new(false, validationError.Replace("{currency}", entity.Currency, StringComparison.Ordinal), null);

        var activeMembers = await (
            from member in _db.EntityMembers
            join account in _db.CustomerAccounts on member.Id equals account.EntityMemberId
            where member.ContractEntityId == entity.Id && member.TenantId == TenantId
                && member.IsActive && account.ContractEntityId == entity.Id
                && account.TenantId == TenantId && account.TeamRole == "Member" && account.IsActive
            select new { Account = account, Member = member })
            .ToListAsync(ct);
        if (activeMembers.Count != request.Allocations.Count
            || activeMembers.Any(member => request.Allocations.All(allocation => allocation.AccountId != member.Account.Id)))
            return new(false, "Refresh the roster and allocate a budget to every active member.", null);

        foreach (var active in activeMembers)
        {
            var allocation = request.Allocations.Single(item => item.AccountId == active.Account.Id);
            var period = Enum.Parse<AllowancePeriod>(allocation.AllowancePeriod, true);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var existingOrders = await _db.MealOrders
                .Where(order => order.ContractEntityId == entity.Id && order.MemberId == active.Member.Id
                    && order.MealDate >= today && order.Status != "CANCELLED")
                .Select(order => new { order.MealDate, order.TotalPrice, order.Quantity })
                .ToListAsync(ct);
            var pendingRequests = await _db.TeamMealOrderRequests
                .Where(order => order.ContractEntityId == entity.Id && order.MemberId == active.Member.Id
                    && order.MealDate >= today && order.Status == "AWAITING_APPROVAL")
                .ToListAsync(ct);
            var futureUsage = existingOrders
                .Select(order => (order.MealDate, order.TotalPrice, order.Quantity))
                .Concat(pendingRequests.Select(order => (order.MealDate, order.TotalPrice, order.Quantity)))
                .GroupBy(order => GetAllowanceRange(order.MealDate, period).Start)
                .Select(group => new
                {
                    Spend = group.Sum(order => order.TotalPrice),
                    Meals = group.Sum(order => order.Quantity)
                });
            if (futureUsage.Any(usage => allocation.Budget < usage.Spend
                    || allocation.MealCountLimit < usage.Meals))
                return new(false, $"The new allocation for {active.Member.FirstName} {active.Member.LastName} is below existing orders and pending requests.", null);

            active.Member.PersonalAllowanceAmount = allocation.Budget;
            active.Member.PersonalAllowancePeriod = period;
            active.Member.PersonalMealCountLimit = allocation.MealCountLimit;
            active.Member.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await GetBudgetAllocationsAsync(adminAccountId, ct);
    }

    public static string? ValidateBudgetAllocations(
        decimal groupBudget, IReadOnlyCollection<TeamMemberBudgetAllocation> allocations)
    {
        if (allocations is null || allocations.Count == 0)
            return "Add at least one active member allocation.";
        if (allocations.Any(allocation => allocation is null))
            return "Each active member must have a complete allocation.";
        if (allocations.Select(allocation => allocation.AccountId).Distinct().Count() != allocations.Count)
            return "Each member can only appear once in the allocation.";
        if (allocations.Any(allocation => allocation.Budget < 0 || decimal.Round(allocation.Budget, 2) != allocation.Budget
                || allocation.MealCountLimit <= 0
                || !Enum.TryParse<AllowancePeriod>(allocation.AllowancePeriod, true, out var period)
                || !Enum.IsDefined(period)))
            return "Each member needs a non-negative two-decimal budget, positive meal count, and valid reset period.";
        if (groupBudget <= 0 || allocations.Sum(allocation => allocation.Budget) != groupBudget)
            return $"Member budgets must total exactly {groupBudget:0.00} {{currency}}.";
        return null;
    }

    public async Task<TeamResult<List<TeamOrderRequestDto>>> ListOrderRequestsAsync(
        Guid accountId, bool wholeTeam, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(accountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (wholeTeam && !caller.IsAdmin) return new(false, AdminOnly, null);

        var query =
            from request in _db.TeamMealOrderRequests.AsNoTracking()
            join member in _db.EntityMembers.AsNoTracking() on request.MemberId equals member.Id
            join account in _db.CustomerAccounts.AsNoTracking() on request.RequestedByAccountId equals account.Id
            where request.ContractEntityId == caller.EntityId && request.TenantId == TenantId
            select new { Request = request, Member = member, Account = account };
        if (!wholeTeam) query = query.Where(row => row.Request.RequestedByAccountId == accountId);

        var rows = await query.OrderByDescending(row => row.Request.CreatedAt).Take(100).ToListAsync(ct);
        return new(true, null, rows.Select(row => ToRequestDto(
            row.Request, $"{row.Member.FirstName} {row.Member.LastName}", row.Account.Email)).ToList());
    }

    public async Task<TeamResult<TeamOrderRequestDto>> ApproveOrderRequestAsync(
        Guid adminAccountId, Guid requestId, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(adminAccountId, ct);
        if (caller is null) return new(false, NotATeamMember, null);
        if (!caller.IsAdmin) return new(false, AdminOnly, null);

        var request = await _db.TeamMealOrderRequests.FirstOrDefaultAsync(item =>
            item.Id == requestId && item.ContractEntityId == caller.EntityId && item.TenantId == TenantId, ct);
        if (request is null) return new(false, "Order request not found.", null);
        if (request.Status is not ("AWAITING_APPROVAL" or "APPROVED"))
            return new(false, "This request has already been reviewed.", null);
        var memberEmail = await _db.CustomerAccounts.AsNoTracking()
            .Where(account => account.Id == request.RequestedByAccountId && account.TenantId == TenantId)
            .Select(account => account.Email)
            .FirstOrDefaultAsync(ct);
        if (memberEmail is null) return new(false, "The requesting member account is no longer available.", null);

        MealOrderService.MealOrderDto order;
        try
        {
            order = await _mealOrders.PlaceOrderAsync(caller.EntityId,
                new MealOrderService.PlaceOrderRequest(request.MemberId, request.MealDate, request.MealType,
                    request.MenuItemName, request.MenuItemId, request.Quantity, TeamOrderRequestId: request.Id), ct);
        }
        catch (InvalidOperationException ex)
        {
            return new(false, ex.Message, null);
        }

        var now = DateTimeOffset.UtcNow;
        await _db.TeamMealOrderRequests
            .Where(item => item.Id == request.Id && item.Status == "AWAITING_APPROVAL")
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, "APPROVED")
                .SetProperty(item => item.ReviewedByAccountId, adminAccountId)
                .SetProperty(item => item.ReviewedAt, now)
                .SetProperty(item => item.UpdatedAt, now), ct);
        request.Status = "APPROVED";
        request.ReviewedByAccountId = adminAccountId;
        request.ReviewedAt = now;
        return new(true, null, ToRequestDto(request, order.MemberName, memberEmail));
    }

    public async Task<TeamResult<bool>> DeclineOrderRequestAsync(
        Guid adminAccountId, Guid requestId, string? reason, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(adminAccountId, ct);
        if (caller is null) return new(false, NotATeamMember, false);
        if (!caller.IsAdmin) return new(false, AdminOnly, false);
        if (reason?.Length > 500) return new(false, "Reason cannot exceed 500 characters.", false);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {TenantId} AND id = {caller.EntityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (entity is null) return new(false, "This group contract is not active.", false);
        var now = DateTimeOffset.UtcNow;
        var updated = await _db.TeamMealOrderRequests
            .Where(item => item.Id == requestId && item.ContractEntityId == caller.EntityId
                && item.TenantId == TenantId && item.Status == "AWAITING_APPROVAL")
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, "DECLINED")
                .SetProperty(item => item.RejectionReason, reason)
                .SetProperty(item => item.ReviewedByAccountId, adminAccountId)
                .SetProperty(item => item.ReviewedAt, now)
                .SetProperty(item => item.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
        return updated == 1
            ? new(true, null, true)
            : new(false, "Pending order request not found.", false);
    }

    public async Task<TeamResult<bool>> CancelOrderRequestAsync(
        Guid accountId, Guid requestId, CancellationToken ct)
    {
        var caller = await LoadCallerAsync(accountId, ct);
        if (caller is null) return new(false, NotATeamMember, false);
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {TenantId} AND id = {caller.EntityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (entity is null) return new(false, "This group contract is not active.", false);
        var request = await _db.TeamMealOrderRequests.AsNoTracking().FirstOrDefaultAsync(item =>
            item.Id == requestId && item.ContractEntityId == caller.EntityId
            && item.RequestedByAccountId == accountId && item.TenantId == TenantId
            && item.Status == "AWAITING_APPROVAL", ct);
        if (request is null) return new(false, "Pending order request not found.", false);
        if (request.MealDate.ToDateTime(TimeOnly.MinValue).AddDays(-1)
                .AddHours(24 - entity.CutoffHoursBefore) < DateTime.UtcNow)
            return new(false, "The cut-off for this meal has passed.", false);
        var now = DateTimeOffset.UtcNow;
        var updated = await _db.TeamMealOrderRequests
            .Where(item => item.Id == request.Id && item.Status == "AWAITING_APPROVAL")
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, "CANCELLED")
                .SetProperty(item => item.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
        return updated == 1 ? new(true, null, true)
            : new(false, "Pending order request not found.", false);
    }

    private static (DateOnly Start, DateOnly End) GetAllowanceRange(DateOnly date, AllowancePeriod period) =>
        period switch
        {
            AllowancePeriod.Daily => (date, date.AddDays(1)),
            AllowancePeriod.Weekly => (
                date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
                date.AddDays(-(((int)date.DayOfWeek + 6) % 7)).AddDays(7)),
            AllowancePeriod.Monthly => (
                new DateOnly(date.Year, date.Month, 1),
                new DateOnly(date.Year, date.Month, 1).AddMonths(1)),
            _ => throw new ArgumentOutOfRangeException(nameof(period), period, "Unsupported allowance period.")
        };

    private static TeamOrderRequestDto ToRequestDto(
        TeamMealOrderRequest request, string memberName, string memberEmail) =>
        new(request.Id, request.MemberId, memberName, memberEmail, request.MealDate,
            request.MealType, request.MenuItemName, request.Quantity, request.UnitPrice,
            request.TotalPrice, request.Status, request.CreatedAt);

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
        var members = await _db.CustomerAccounts.CountAsync(account =>
            account.ContractEntityId == caller.EntityId && account.TenantId == TenantId
            && account.TeamRole == "Member" && account.Status == CustomerAccountStatus.Approved
            && account.IsActive, ct);
        var upcoming = await _db.MealOrders.CountAsync(o => o.ContractEntityId == caller.EntityId
            && o.MealDate >= today && o.Status != "CANCELLED", ct);
        var ledger = await _db.CreditLedger.AsNoTracking()
            .Where(l => l.ContractEntityId == caller.EntityId && l.TenantId == TenantId)
            .OrderByDescending(l => l.CreatedAt).Take(10)
            .Select(l => new TeamLedgerDto(l.CreatedAt, l.TransactionType, l.Amount, l.RunningBalance, l.Description))
            .ToListAsync(ct);

        var e = caller.Entity;
        var allocations = await (
            from member in _db.EntityMembers.AsNoTracking()
            join account in _db.CustomerAccounts.AsNoTracking() on member.Id equals account.EntityMemberId
            where member.ContractEntityId == caller.EntityId && member.IsActive
                && account.ContractEntityId == caller.EntityId && account.TenantId == TenantId
                && account.TeamRole == "Member" && account.IsActive
            select new { member.PersonalAllowanceAmount, member.PersonalMealCountLimit, member.PersonalAllowancePeriod })
            .ToListAsync(ct);
        var allocatedBudget = allocations.Sum(member => member.PersonalAllowanceAmount ?? 0m);
        var allocationsConfigured = allocations.Count > 0
            && allocatedBudget == e.CreditLimit
            && allocations.All(member => member.PersonalAllowanceAmount is not null
                && member.PersonalMealCountLimit is not null && member.PersonalAllowancePeriod is not null);
        return new(true, null, new TeamSummaryDto(
            e.Name, e.BillingMode.ToString(), e.Currency, e.CreditBalance,
            e.CreditLimit, allocatedBudget, allocationsConfigured, members, upcoming, ledger));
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
            var entity = await _db.ContractEntities
                .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {TenantId} AND id = {caller.EntityId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (entity is null)
            {
                await tx.RollbackAsync(ct);
                return new(false, "This group contract is not active.", false);
            }
            var now = DateTimeOffset.UtcNow;
            await _db.CustomerAccounts.Where(a => a.Id == target.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsActive, active).SetProperty(a => a.UpdatedAt, now), ct);
            if (target.EntityMemberId is { } memberId)
                await _db.EntityMembers.Where(m => m.Id == memberId && m.ContractEntityId == caller.EntityId)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsActive, active).SetProperty(m => m.UpdatedAt, now), ct);
            if (!active)
            {
                await _db.TeamMealOrderRequests
                    .Where(request => request.RequestedByAccountId == target.Id
                        && request.Status == "AWAITING_APPROVAL")
                    .ExecuteUpdateAsync(update => update
                        .SetProperty(request => request.Status, "CANCELLED")
                        .SetProperty(request => request.UpdatedAt, now), ct);
            {
                await _db.TeamMealOrderRequests
                    .Where(request => request.RequestedByAccountId == target.Id
                        && request.Status == "AWAITING_APPROVAL")
                    .ExecuteUpdateAsync(update => update
                        .SetProperty(request => request.Status, "CANCELLED")
                        .SetProperty(request => request.UpdatedAt, now), ct);
                // Sign them out everywhere; access tokens lapse on their own short expiry.
                await _db.CustomerRefreshTokens.Where(t => t.CustomerAccountId == target.Id && t.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            }
            }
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

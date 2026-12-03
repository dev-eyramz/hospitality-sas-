using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

/// <summary>
/// Manages contract entities (Corporate/Institutional and Family)
/// for the meal booking system. Tenants create entities to represent
/// their clients who book meals.
/// </summary>
public class ContractEntityService
{
    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public ContractEntityService(AppDbContext db, TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
    }

    // DTOs
    public record ContractEntityDto(
        Guid Id, Guid TenantId, Guid? ContractMealPlanId, string? ContractMealPlanName,
        string Name, string EntityType, string BillingMode,
        decimal CreditLimit, decimal CreditBalance, string Currency,
        decimal AllowanceAmount, string? AllowancePeriod, bool AllowExcessCopay,
        int CutoffHoursBefore, int? MealTimesPerWeek, int? MealTimesPerMonth,
        string ActiveDays, string? AdminName, string? AdminEmail, string? AdminPhone,
        string? ContactAddress,
        string Status, DateTimeOffset CreatedAt,
        int? PayAsYouEatCollectionDays = null
    );

    public record CreateEntityRequest(
        string Name, string EntityType = "CORPORATE", string BillingMode = "PREPAID",
        decimal CreditLimit = 0, string? Currency = null,
        decimal AllowanceAmount = 0, string? AllowancePeriod = null,
        bool AllowExcessCopay = false, int? CutoffHoursBefore = null,
        int? MealTimesPerWeek = null, int? MealTimesPerMonth = null,
        string? ActiveDays = null, string? AdminName = null,
        string? AdminEmail = null, string? AdminPhone = null,
        string? ContactAddress = null,
        Guid? ContractMealPlanId = null,
        int? PayAsYouEatCollectionDays = null
    );

    public record UpdateEntityRequest(
        string? Name, string? BillingMode, decimal? CreditLimit,
        decimal? AllowanceAmount, string? AllowancePeriod,
        bool? AllowExcessCopay, int? CutoffHoursBefore,
        int? MealTimesPerWeek, int? MealTimesPerMonth,
        string? ActiveDays, string? AdminName, string? AdminEmail,
        string? AdminPhone, string? Status,
        string? ContactAddress = null, bool ClearContactAddress = false,
        Guid? ContractMealPlanId = null, bool ClearContractMealPlan = false,
        bool ClearAllowancePeriod = false, bool ClearMealTimesPerWeek = false,
        bool ClearMealTimesPerMonth = false,
        int? PayAsYouEatCollectionDays = null
    );

    public record DashboardDto(
        decimal TotalCreditBalance, int TotalMembers, int ActiveMembers,
        int OrdersToday, int OrdersThisWeek, decimal SpendToday, decimal SpendThisWeek,
        List<RecentOrderDto> RecentOrders
    );

    public record RecentOrderDto(
        Guid Id, string MemberName, string MenuItemName, string MealType,
        DateOnly MealDate, string Status, decimal TotalPrice, DateTimeOffset CreatedAt
    );

    /// <summary>
    /// Lists all contract entities for a tenant.
    /// </summary>
    public async Task<List<ContractEntityDto>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        var entities = await _db.ContractEntities
            .AsNoTracking()
            .Include(entity => entity.ContractMealPlan)
            .Where(e => e.TenantId == tenantId)
            .OrderByDescending(e => e.CreatedAt)
            .Select(e => new ContractEntityDto(
                e.Id, e.TenantId, e.ContractMealPlanId,
                e.ContractMealPlan == null ? null : e.ContractMealPlan.Name,
                e.Name, e.EntityType.ToString(),
                e.BillingMode == BillingMode.PayAsYouEat ? "PAY_AS_YOU_EAT"
                    : e.BillingMode == BillingMode.Postpaid ? "POSTPAID" : "PREPAID",
                e.CreditLimit, e.CreditBalance, e.Currency,
                e.AllowanceAmount, e.AllowancePeriod != null ? e.AllowancePeriod.ToString() : null, e.AllowExcessCopay,
                e.CutoffHoursBefore, e.MealTimesPerWeek, e.MealTimesPerMonth,
                e.ActiveDays, e.AdminName, e.AdminEmail, e.AdminPhone, e.ContactAddress,
                e.Status, e.CreatedAt, e.PayAsYouEatCollectionDays
            ))
            .ToListAsync(ct);

        return entities;
    }

    /// <summary>
    /// Gets a specific contract entity by ID.
    /// </summary>
    public async Task<ContractEntityDto?> GetAsync(Guid tenantId, Guid id, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .AsNoTracking()
            .Include(e => e.ContractMealPlan)
            .FirstOrDefaultAsync(e => e.TenantId == tenantId && e.Id == id, ct);

        return entity is null ? null : ToDto(entity);
    }

    public async Task<ContractEntityDto?> GetAsync(Guid id, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .AsNoTracking()
            .Include(candidate => candidate.ContractMealPlan)
            .FirstOrDefaultAsync(candidate => candidate.Id == id, ct);
        return entity is null ? null : ToDto(entity);
    }

    /// <summary>
    /// Creates a new contract entity for a tenant.
    /// </summary>
    public async Task<ContractEntityDto> CreateAsync(Guid tenantId, CreateEntityRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 100)
            throw new InvalidOperationException("Contract entity name must contain 1 to 100 characters.");
        if (!Enum.TryParse<ContractEntityType>(request.EntityType, true, out var entityType)
            || !Enum.IsDefined(entityType))
            throw new InvalidOperationException("Choose a valid contract entity type.");
        if (!ContractMealPlanService.TryParseBillingMode(request.BillingMode, out var billingMode))
            throw new InvalidOperationException("Choose a valid billing mode.");
        if (billingMode == BillingMode.Postpaid && request.CreditLimit <= 0)
            throw new InvalidOperationException("Postpaid contracts require a positive credit limit.");
        if (request.CreditLimit < 0 || request.AllowanceAmount < 0)
            throw new InvalidOperationException("Credit limit and allowance cannot be negative.");
        if (request.MealTimesPerWeek is <= 0 || request.MealTimesPerMonth is <= 0)
            throw new InvalidOperationException("Meal frequency caps must be positive or left blank.");
        if (!string.IsNullOrWhiteSpace(request.AllowancePeriod)
            && !Enum.TryParse<AllowancePeriod>(request.AllowancePeriod, true, out _))
            throw new InvalidOperationException("Choose a valid allowance period.");

        var plan = await GetApplicablePlanAsync(tenantId, request.ContractMealPlanId, entityType, null, ct);
        billingMode = plan?.BillingMode ?? billingMode;
        ValidatePayAsYouEatCollectionDays(billingMode, request.PayAsYouEatCollectionDays);
        var cutoffHoursBefore = plan?.CutoffHoursBefore ?? request.CutoffHoursBefore;
        if (cutoffHoursBefore is null)
            throw new InvalidOperationException("Set an order cut-off or choose a contract plan.");
        if (cutoffHoursBefore is < 0 or > 168)
            throw new InvalidOperationException("Cut-off must be between 0 and 168 hours.");

        if (!ContractMealPlanService.TryNormalizeDays(plan?.ActiveDays ?? request.ActiveDays, out var activeDays))
            throw new InvalidOperationException("Select at least one valid active day.");

        var configuredCurrency = plan?.Currency ?? request.Currency;
        if (string.IsNullOrWhiteSpace(configuredCurrency))
        {
            configuredCurrency = await _db.Tenants.AsNoTracking()
                .Where(tenant => tenant.Id == tenantId)
                .Select(tenant => tenant.CurrencyCode)
                .FirstOrDefaultAsync(ct);
        }
        var currency = configuredCurrency?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(currency)
            || currency.Length != 3
            || !await _db.IsoCurrencies.AsNoTracking().AnyAsync(item => item.Code == currency, ct))
            throw new InvalidOperationException("Configure a supported ISO currency for the tenant or provide a valid contract currency.");

        var entity = new ContractEntity
        {
            TenantId = tenantId,
            Name = request.Name.Trim(),
            ContractMealPlanId = plan?.Id,
            ContractMealPlan = plan,
            EntityType = entityType,
            BillingMode = billingMode,
            CreditLimit = plan?.CreditLimit ?? request.CreditLimit,
            CreditBalance = 0,
            Currency = currency,
            PayAsYouEatCollectionDays = billingMode == BillingMode.PayAsYouEat
                ? request.PayAsYouEatCollectionDays
                : null,
            AllowanceAmount = plan?.AllowanceAmount ?? request.AllowanceAmount,
            AllowancePeriod = plan?.AllowancePeriod ?? (!string.IsNullOrWhiteSpace(request.AllowancePeriod)
                ? Enum.Parse<AllowancePeriod>(request.AllowancePeriod, ignoreCase: true)
                : null),
            AllowExcessCopay = plan?.AllowExcessCopay ?? request.AllowExcessCopay,
            CutoffHoursBefore = cutoffHoursBefore.Value,
            MealTimesPerWeek = plan?.MealTimesPerWeek ?? request.MealTimesPerWeek,
            MealTimesPerMonth = plan?.MealTimesPerMonth ?? request.MealTimesPerMonth,
            ActiveDays = plan?.ActiveDays ?? activeDays,
            AdminName = request.AdminName,
            AdminEmail = request.AdminEmail,
            AdminPhone = request.AdminPhone,
            ContactAddress = request.ContactAddress?.Trim(),
            Status = "ACTIVE",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.ContractEntities.Add(entity);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return ToDto(entity);
    }

    /// <summary>
    /// Updates an existing contract entity.
    /// </summary>
    public async Task<ContractEntityDto?> UpdateAsync(
        Guid tenantId, Guid id, UpdateEntityRequest request, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .Include(candidate => candidate.ContractMealPlan)
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId && candidate.Id == id, ct);
        if (entity is null) return null;

        var billingMode = entity.BillingMode;
        if (request.BillingMode is not null)
        {
            if (!ContractMealPlanService.TryParseBillingMode(request.BillingMode, out billingMode))
                throw new InvalidOperationException("Choose a valid billing mode.");
        }
        if (billingMode == BillingMode.Postpaid && (request.CreditLimit ?? entity.CreditLimit) <= 0)
            throw new InvalidOperationException("Postpaid contracts require a positive credit limit.");
        if (request.Name is not null && (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 100))
            throw new InvalidOperationException("Contract entity name must contain 1 to 100 characters.");
        if (request.CreditLimit < 0 || request.AllowanceAmount < 0)
            throw new InvalidOperationException("Credit limit and allowance cannot be negative.");
        if (request.CutoffHoursBefore is < 0 or > 168)
            throw new InvalidOperationException("Cut-off must be between 0 and 168 hours.");
        if (request.MealTimesPerWeek is <= 0 || request.MealTimesPerMonth is <= 0)
            throw new InvalidOperationException("Meal frequency caps must be positive or left blank.");
        if (!string.IsNullOrWhiteSpace(request.AllowancePeriod)
            && !Enum.TryParse<AllowancePeriod>(request.AllowancePeriod, true, out _))
            throw new InvalidOperationException("Choose a valid allowance period.");
        if (request.ActiveDays is not null
            && !ContractMealPlanService.TryNormalizeDays(request.ActiveDays, out _))
            throw new InvalidOperationException("Select at least one valid active day.");

        var plan = await GetApplicablePlanAsync(
            tenantId, request.ContractMealPlanId, entity.EntityType, entity.ContractMealPlanId, ct);
        billingMode = plan?.BillingMode ?? billingMode;
        ValidatePayAsYouEatCollectionDays(
            billingMode,
            billingMode == BillingMode.PayAsYouEat
                ? request.PayAsYouEatCollectionDays ?? entity.PayAsYouEatCollectionDays
                : null);
        if (plan is not null)
        {
            entity.ContractMealPlanId = plan.Id;
            entity.ContractMealPlan = plan;
            ApplyPlan(entity, plan);
        }
        else if (request.ClearContractMealPlan)
        {
            entity.ContractMealPlanId = null;
            entity.ContractMealPlan = null;
        }

        if (request.Name is not null) entity.Name = request.Name.Trim();
        entity.BillingMode = billingMode;
        if (billingMode == BillingMode.PayAsYouEat)
        {
            if (request.PayAsYouEatCollectionDays.HasValue)
                entity.PayAsYouEatCollectionDays = request.PayAsYouEatCollectionDays;
        }
        else
        {
            entity.PayAsYouEatCollectionDays = null;
        }
        if (request.CreditLimit.HasValue) entity.CreditLimit = request.CreditLimit.Value;
        if (request.AllowanceAmount.HasValue) entity.AllowanceAmount = request.AllowanceAmount.Value;
        if (!string.IsNullOrWhiteSpace(request.AllowancePeriod))
            entity.AllowancePeriod = Enum.Parse<AllowancePeriod>(request.AllowancePeriod, ignoreCase: true);
        else if (request.ClearAllowancePeriod || request.AllowancePeriod is not null)
            entity.AllowancePeriod = null;
        if (request.AllowExcessCopay.HasValue) entity.AllowExcessCopay = request.AllowExcessCopay.Value;
        if (request.CutoffHoursBefore.HasValue) entity.CutoffHoursBefore = request.CutoffHoursBefore.Value;
        if (request.MealTimesPerWeek.HasValue) entity.MealTimesPerWeek = request.MealTimesPerWeek.Value;
        else if (request.ClearMealTimesPerWeek) entity.MealTimesPerWeek = null;
        if (request.MealTimesPerMonth.HasValue) entity.MealTimesPerMonth = request.MealTimesPerMonth.Value;
        else if (request.ClearMealTimesPerMonth) entity.MealTimesPerMonth = null;
        if (request.ActiveDays is not null)
        {
            ContractMealPlanService.TryNormalizeDays(request.ActiveDays, out var normalizedDays);
            entity.ActiveDays = normalizedDays;
        }
        if (request.AdminName is not null) entity.AdminName = request.AdminName;
        if (request.AdminEmail is not null) entity.AdminEmail = request.AdminEmail;
        if (request.AdminPhone is not null) entity.AdminPhone = request.AdminPhone;
        if (request.ContactAddress is not null) entity.ContactAddress = request.ContactAddress.Trim();
        else if (request.ClearContactAddress) entity.ContactAddress = null;
        if (request.Status is not null) entity.Status = request.Status;

        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return ToDto(entity);
    }

    public async Task<ContractEntityDto?> ApplyPlanAsync(
        Guid tenantId, Guid entityId, Guid planId, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .Include(candidate => candidate.ContractMealPlan)
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                && candidate.Id == entityId, ct);
        if (entity is null)
            return null;

        var plan = await GetApplicablePlanAsync(
            tenantId, planId, entity.EntityType, existingPlanId: null, ct);
        if (plan is null)
            throw new InvalidOperationException("Choose an active contract plan offered by this tenant.");
        if (plan.BillingMode == BillingMode.PayAsYouEat
            && entity.PayAsYouEatCollectionDays is not (>= 1 and <= 365))
            throw new InvalidOperationException("Set a valid Pay As You Eat payment window before applying this plan.");

        entity.ContractMealPlanId = plan.Id;
        entity.ContractMealPlan = plan;
        ApplyPlan(entity, plan);
        if (plan.BillingMode != BillingMode.PayAsYouEat)
            entity.PayAsYouEatCollectionDays = null;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return ToDto(entity);
    }

    public async Task<ContractEntityDto?> ApplyCustomTermsAsync(
        Guid tenantId, Guid entityId,
        ContractMealPlanService.SaveContractMealPlanRequest terms,
        CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .Include(candidate => candidate.ContractMealPlan)
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                && candidate.Id == entityId, ct);
        if (entity is null)
            return null;

        var validationError = ContractMealPlanService.Validate(terms);
        if (validationError is not null)
            throw new InvalidOperationException(validationError);
        if (!Enum.TryParse<ContractEntityType>(terms.EntityType, true, out var entityType)
            || entityType != entity.EntityType)
            throw new InvalidOperationException("A custom contract proposal must match this entity's type.");
        if (!string.Equals(terms.Currency.Trim(), entity.Currency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Currency changes require tenant support and cannot be proposed here.");
        if (!ContractMealPlanService.TryNormalizeDays(terms.ActiveDays, out var activeDays))
            throw new InvalidOperationException("Select at least one valid active day.");

        entity.ContractMealPlanId = null;
        entity.ContractMealPlan = null;
        entity.BillingMode = Enum.Parse<BillingMode>(terms.BillingMode, true);
        entity.CreditLimit = terms.CreditLimit;
        entity.AllowanceAmount = terms.AllowanceAmount;
        entity.AllowancePeriod = terms.AllowancePeriod is null
            ? null
            : Enum.Parse<AllowancePeriod>(terms.AllowancePeriod, true);
        entity.AllowExcessCopay = terms.AllowExcessCopay;
        entity.CutoffHoursBefore = terms.CutoffHoursBefore;
        entity.MealTimesPerWeek = terms.MealTimesPerWeek;
        entity.MealTimesPerMonth = terms.MealTimesPerMonth;
        entity.ActiveDays = activeDays;
        entity.UpdatedAt = DateTimeOffset.UtcNow;

        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return ToDto(entity);
    }

    /// <summary>
    /// Deletes a contract entity.
    /// </summary>
    public async Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId && candidate.Id == id, ct);
        if (entity is null) return false;

        _db.ContractEntities.Remove(entity);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return true;
    }

    /// <summary>
    /// Gets dashboard summary for a contract entity.
    /// </summary>
    public async Task<DashboardDto?> GetDashboardAsync(Guid tenantId, Guid entityId, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.TenantId == tenantId && e.Id == entityId, ct);
        if (entity is null) return null;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var weekStart = today.AddDays(-(int)today.DayOfWeek);

        var totalMembers = await _db.EntityMembers.CountAsync(m => m.ContractEntityId == entityId, ct);
        var activeMembers = await _db.EntityMembers.CountAsync(m => m.ContractEntityId == entityId && m.IsActive, ct);
        var ordersToday = await _db.MealOrders.CountAsync(o => o.ContractEntityId == entityId && o.MealDate == today, ct);
        var ordersThisWeek = await _db.MealOrders.CountAsync(o => o.ContractEntityId == entityId && o.MealDate >= weekStart && o.MealDate <= today, ct);
        var spendToday = await _db.MealOrders.Where(o => o.ContractEntityId == entityId && o.MealDate == today && o.Status != "CANCELLED").SumAsync(o => o.TotalPrice, ct);
        var spendThisWeek = await _db.MealOrders.Where(o => o.ContractEntityId == entityId && o.MealDate >= weekStart && o.MealDate <= today && o.Status != "CANCELLED").SumAsync(o => o.TotalPrice, ct);

        var recentOrders = await _db.MealOrders
            .AsNoTracking()
            .Where(o => o.ContractEntityId == entityId)
            .OrderByDescending(o => o.CreatedAt)
            .Take(10)
            .Select(o => new RecentOrderDto(
                o.Id,
                o.Member != null ? o.Member.FirstName + " " + o.Member.LastName : "",
                o.MenuItemName, o.MealType, o.MealDate,
                o.Status, o.TotalPrice, o.CreatedAt
            ))
            .ToListAsync(ct);

        return new DashboardDto(
            entity.CreditBalance, totalMembers, activeMembers,
            ordersToday, ordersThisWeek, spendToday, spendThisWeek,
            recentOrders
        );
    }

    private static ContractEntityDto ToDto(ContractEntity e) => new(
        e.Id, e.TenantId, e.ContractMealPlanId, e.ContractMealPlan?.Name,
        e.Name, e.EntityType.ToString(), e.BillingMode == BillingMode.PayAsYouEat
            ? "PAY_AS_YOU_EAT"
            : e.BillingMode.ToString().ToUpperInvariant(),
        e.CreditLimit, e.CreditBalance, e.Currency,
        e.AllowanceAmount, e.AllowancePeriod?.ToString(), e.AllowExcessCopay,
        e.CutoffHoursBefore, e.MealTimesPerWeek, e.MealTimesPerMonth,
        e.ActiveDays, e.AdminName, e.AdminEmail, e.AdminPhone, e.ContactAddress,
        e.Status, e.CreatedAt, e.PayAsYouEatCollectionDays
    );

    private static void ValidatePayAsYouEatCollectionDays(BillingMode billingMode, int? collectionDays)
    {
        if (billingMode == BillingMode.PayAsYouEat && collectionDays is not (>= 1 and <= 365))
            throw new InvalidOperationException("Set a payment collection period between 1 and 365 days for Pay As You Eat.");
        if (billingMode != BillingMode.PayAsYouEat && collectionDays is not null)
            throw new InvalidOperationException("A payment collection period can only be set for Pay As You Eat.");
    }

    private static void ApplyPlan(ContractEntity entity, ContractMealPlan plan)
    {
        entity.BillingMode = plan.BillingMode;
        entity.CreditLimit = plan.CreditLimit;
        entity.Currency = plan.Currency;
        entity.AllowanceAmount = plan.AllowanceAmount;
        entity.AllowancePeriod = plan.AllowancePeriod;
        entity.AllowExcessCopay = plan.AllowExcessCopay;
        entity.CutoffHoursBefore = plan.CutoffHoursBefore;
        entity.MealTimesPerWeek = plan.MealTimesPerWeek;
        entity.MealTimesPerMonth = plan.MealTimesPerMonth;
        entity.ActiveDays = plan.ActiveDays;
    }

    private async Task<ContractMealPlan?> GetApplicablePlanAsync(
        Guid tenantId, Guid? planId, ContractEntityType entityType,
        Guid? existingPlanId, CancellationToken ct)
    {
        if (!planId.HasValue)
            return null;

        var plan = await _db.ContractMealPlans.FirstOrDefaultAsync(
            candidate => candidate.TenantId == tenantId && candidate.Id == planId.Value, ct);
        if (plan is null || (!plan.IsActive && plan.Id != existingPlanId))
            throw new InvalidOperationException("Selected contract plan is not active or does not belong to this tenant.");
        if (plan.EntityType != entityType)
            throw new InvalidOperationException("Selected contract plan does not match the contract entity type.");
        return plan;
    }
}

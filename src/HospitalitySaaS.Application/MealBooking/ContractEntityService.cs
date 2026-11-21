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

    public ContractEntityService(AppDbContext db)
    {
        _db = db;
    }

    // DTOs
    public record ContractEntityDto(
        Guid Id, Guid TenantId, string Name, string EntityType, string BillingMode,
        decimal CreditLimit, decimal CreditBalance, string Currency,
        decimal AllowanceAmount, string? AllowancePeriod, bool AllowExcessCopay,
        int CutoffHoursBefore, int? MealTimesPerWeek, int? MealTimesPerMonth,
        string ActiveDays, string? AdminName, string? AdminEmail, string? AdminPhone,
        string Status, DateTimeOffset CreatedAt
    );

    public record CreateEntityRequest(
        string Name, string EntityType = "CORPORATE", string BillingMode = "PREPAID",
        decimal CreditLimit = 0, string Currency = "GHS",
        decimal AllowanceAmount = 0, string? AllowancePeriod = null,
        bool AllowExcessCopay = false, int CutoffHoursBefore = 14,
        int? MealTimesPerWeek = null, int? MealTimesPerMonth = null,
        string? ActiveDays = null, string? AdminName = null,
        string? AdminEmail = null, string? AdminPhone = null
    );

    public record UpdateEntityRequest(
        string? Name, string? BillingMode, decimal? CreditLimit,
        decimal? AllowanceAmount, string? AllowancePeriod,
        bool? AllowExcessCopay, int? CutoffHoursBefore,
        int? MealTimesPerWeek, int? MealTimesPerMonth,
        string? ActiveDays, string? AdminName, string? AdminEmail,
        string? AdminPhone, string? Status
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
            .Where(e => e.TenantId == tenantId)
            .OrderByDescending(e => e.CreatedAt)
            .Select(e => new ContractEntityDto(
                e.Id, e.TenantId, e.Name, e.EntityType.ToString(), e.BillingMode.ToString(),
                e.CreditLimit, e.CreditBalance, e.Currency,
                e.AllowanceAmount, e.AllowancePeriod != null ? e.AllowancePeriod.ToString() : null, e.AllowExcessCopay,
                e.CutoffHoursBefore, e.MealTimesPerWeek, e.MealTimesPerMonth,
                e.ActiveDays, e.AdminName, e.AdminEmail, e.AdminPhone,
                e.Status, e.CreatedAt
            ))
            .ToListAsync(ct);

        return entities;
    }

    /// <summary>
    /// Gets a specific contract entity by ID.
    /// </summary>
    public async Task<ContractEntityDto?> GetAsync(Guid id, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id, ct);

        return entity is null ? null : ToDto(entity);
    }

    /// <summary>
    /// Creates a new contract entity for a tenant.
    /// </summary>
    public async Task<ContractEntityDto> CreateAsync(Guid tenantId, CreateEntityRequest request, CancellationToken ct)
    {
        var entity = new ContractEntity
        {
            TenantId = tenantId,
            Name = request.Name,
            EntityType = Enum.Parse<ContractEntityType>(request.EntityType, ignoreCase: true),
            BillingMode = Enum.Parse<BillingMode>(request.BillingMode, ignoreCase: true),
            CreditLimit = request.CreditLimit,
            CreditBalance = 0,
            Currency = request.Currency,
            AllowanceAmount = request.AllowanceAmount,
            AllowancePeriod = request.AllowancePeriod is not null
                ? Enum.Parse<AllowancePeriod>(request.AllowancePeriod, ignoreCase: true)
                : null,
            AllowExcessCopay = request.AllowExcessCopay,
            CutoffHoursBefore = request.CutoffHoursBefore,
            MealTimesPerWeek = request.MealTimesPerWeek,
            MealTimesPerMonth = request.MealTimesPerMonth,
            ActiveDays = request.ActiveDays ?? "MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY",
            AdminName = request.AdminName,
            AdminEmail = request.AdminEmail,
            AdminPhone = request.AdminPhone,
            Status = "ACTIVE",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.ContractEntities.Add(entity);
        await _db.SaveChangesAsync(ct);

        return ToDto(entity);
    }

    /// <summary>
    /// Updates an existing contract entity.
    /// </summary>
    public async Task<ContractEntityDto?> UpdateAsync(Guid id, UpdateEntityRequest request, CancellationToken ct)
    {
        var entity = await _db.ContractEntities.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entity is null) return null;

        if (request.Name is not null) entity.Name = request.Name;
        if (request.BillingMode is not null)
            entity.BillingMode = Enum.Parse<BillingMode>(request.BillingMode, ignoreCase: true);
        if (request.CreditLimit.HasValue) entity.CreditLimit = request.CreditLimit.Value;
        if (request.AllowanceAmount.HasValue) entity.AllowanceAmount = request.AllowanceAmount.Value;
        if (request.AllowancePeriod is not null)
            entity.AllowancePeriod = Enum.Parse<AllowancePeriod>(request.AllowancePeriod, ignoreCase: true);
        if (request.AllowExcessCopay.HasValue) entity.AllowExcessCopay = request.AllowExcessCopay.Value;
        if (request.CutoffHoursBefore.HasValue) entity.CutoffHoursBefore = request.CutoffHoursBefore.Value;
        if (request.MealTimesPerWeek.HasValue) entity.MealTimesPerWeek = request.MealTimesPerWeek.Value;
        if (request.MealTimesPerMonth.HasValue) entity.MealTimesPerMonth = request.MealTimesPerMonth.Value;
        if (request.ActiveDays is not null) entity.ActiveDays = request.ActiveDays;
        if (request.AdminName is not null) entity.AdminName = request.AdminName;
        if (request.AdminEmail is not null) entity.AdminEmail = request.AdminEmail;
        if (request.AdminPhone is not null) entity.AdminPhone = request.AdminPhone;
        if (request.Status is not null) entity.Status = request.Status;

        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        return ToDto(entity);
    }

    /// <summary>
    /// Deletes a contract entity.
    /// </summary>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var entity = await _db.ContractEntities.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entity is null) return false;

        _db.ContractEntities.Remove(entity);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Gets dashboard summary for a contract entity.
    /// </summary>
    public async Task<DashboardDto?> GetDashboardAsync(Guid entityId, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == entityId, ct);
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
        e.Id, e.TenantId, e.Name, e.EntityType.ToString(), e.BillingMode.ToString(),
        e.CreditLimit, e.CreditBalance, e.Currency,
        e.AllowanceAmount, e.AllowancePeriod?.ToString(), e.AllowExcessCopay,
        e.CutoffHoursBefore, e.MealTimesPerWeek, e.MealTimesPerMonth,
        e.ActiveDays, e.AdminName, e.AdminEmail, e.AdminPhone,
        e.Status, e.CreatedAt
    );
}

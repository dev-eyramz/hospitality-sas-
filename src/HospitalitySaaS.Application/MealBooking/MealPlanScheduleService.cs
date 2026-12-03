using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

/// <summary>
/// Manages meal plan schedules — the menu matrices published by tenants
/// for specific date ranges, days of week, and meal types.
/// </summary>
public class MealPlanScheduleService
{
    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;
    private readonly MealTypeCatalogService _mealTypes;

    public MealPlanScheduleService(
        AppDbContext db,
        TenantSessionCommandInterceptor sessionInterceptor,
        MealTypeCatalogService mealTypes)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
        _mealTypes = mealTypes;
    }

    // DTOs
    public record ScheduleDto(
        Guid Id, Guid TenantId, string CurrencyCode, string Name,
        DateOnly ValidFrom, DateOnly ValidTo,
        string ActiveDays, string MealType, string? ShiftPattern,
        List<ScheduleMenuItem>? MenuItems, string Status,
        DateTimeOffset CreatedAt
    );

    public record CreateScheduleRequest(
        string Name, DateOnly ValidFrom, DateOnly ValidTo,
        string? ActiveDays, string MealType,
        string? ShiftPattern = null, List<ScheduleMenuItem>? MenuItems = null
    );

    public record UpdateScheduleRequest(
        string? Name, DateOnly? ValidFrom, DateOnly? ValidTo,
        string? ActiveDays, string? MealType, string? ShiftPattern,
        List<ScheduleMenuItem>? MenuItems, string? Status
    );

    /// <summary>
    /// Lists all meal plan schedules for a tenant.
    /// </summary>
    public async Task<List<ScheduleDto>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        var currencyCode = await GetTenantCurrencyCodeAsync(tenantId, ct);
        var schedules = await _db.MealPlanSchedules
            .AsNoTracking()
            .Where(s => s.TenantId == tenantId)
            .OrderByDescending(s => s.ValidFrom)
            .ToListAsync(ct);

        return schedules.Select(schedule => ToDto(schedule, currencyCode)).ToList();
    }

    /// <summary>
    /// Gets a specific schedule by ID.
    /// </summary>
    public async Task<ScheduleDto?> GetAsync(Guid id, CancellationToken ct)
    {
        var schedule = await _db.MealPlanSchedules
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (schedule is null)
            return null;
        var currencyCode = await GetTenantCurrencyCodeAsync(schedule.TenantId, ct);
        return ToDto(schedule, currencyCode);
    }

    /// <summary>
    /// Gets published schedules available for a specific date and meal type.
    /// Used by members when placing orders.
    /// </summary>
    public async Task<List<ScheduleDto>> GetAvailableAsync(Guid tenantId, DateOnly date, string? mealType, CancellationToken ct)
    {
        var dayOfWeek = date.DayOfWeek.ToString().ToUpperInvariant();
        var activeMealTypes = await _mealTypes.GetActiveCodesAsync(tenantId, ct);
        var normalizedMealType = MealTypeCatalogService.NormalizeCode(mealType);

        var query = _db.MealPlanSchedules
            .AsNoTracking()
            .Where(s => s.TenantId == tenantId
                && activeMealTypes.Contains(s.MealType)
                && s.Status == "PUBLISHED"
                && s.ValidFrom <= date
                && s.ValidTo >= date
                && s.ActiveDays.Contains(dayOfWeek));

        if (normalizedMealType is not null)
            query = query.Where(s => s.MealType == normalizedMealType);

        var schedules = await query.ToListAsync(ct);
        var currencyCode = await GetTenantCurrencyCodeAsync(tenantId, ct);
        return schedules.Select(schedule => ToDto(schedule, currencyCode)).ToList();
    }

    /// <summary>
    /// Creates a new meal plan schedule.
    /// </summary>
    public async Task<ScheduleDto> CreateAsync(Guid tenantId, CreateScheduleRequest request, CancellationToken ct)
    {
        var mealType = MealTypeCatalogService.NormalizeCode(request.MealType);
        if (!await _mealTypes.IsActiveAsync(tenantId, mealType, ct))
            throw new InvalidOperationException("Select an active meal type from this tenant's catalog.");

        var schedule = new MealPlanSchedule
        {
            TenantId = tenantId,
            Name = request.Name,
            ValidFrom = request.ValidFrom,
            ValidTo = request.ValidTo,
            ActiveDays = request.ActiveDays ?? "MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY",
            MealType = mealType!,
            ShiftPattern = request.ShiftPattern,
            MenuItems = request.MenuItems ?? new List<ScheduleMenuItem>(),
            Status = "DRAFT",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.MealPlanSchedules.Add(schedule);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        var currencyCode = await GetTenantCurrencyCodeAsync(tenantId, ct);
        return ToDto(schedule, currencyCode);
    }

    /// <summary>
    /// Updates an existing schedule.
    /// </summary>
    public async Task<ScheduleDto?> UpdateAsync(Guid id, UpdateScheduleRequest request, CancellationToken ct)
    {
        var schedule = await _db.MealPlanSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (schedule is null) return null;

        if (request.Name is not null) schedule.Name = request.Name;
        if (request.ValidFrom.HasValue) schedule.ValidFrom = request.ValidFrom.Value;
        if (request.ValidTo.HasValue) schedule.ValidTo = request.ValidTo.Value;
        if (request.ActiveDays is not null) schedule.ActiveDays = request.ActiveDays;
        if (request.MealType is not null)
        {
            var mealType = MealTypeCatalogService.NormalizeCode(request.MealType);
            if (!await _mealTypes.IsActiveAsync(schedule.TenantId, mealType, ct))
                throw new InvalidOperationException("Select an active meal type from this tenant's catalog.");
            schedule.MealType = mealType!;
        }
        if (request.ShiftPattern is not null) schedule.ShiftPattern = request.ShiftPattern;
        if (request.MenuItems is not null) schedule.MenuItems = request.MenuItems;
        if (request.Status is not null) schedule.Status = request.Status;

        schedule.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        var currencyCode = await GetTenantCurrencyCodeAsync(schedule.TenantId, ct);
        return ToDto(schedule, currencyCode);
    }

    /// <summary>
    /// Publishes a draft schedule (makes it available for ordering).
    /// </summary>
    public async Task<bool> PublishAsync(Guid id, CancellationToken ct)
    {
        var schedule = await _db.MealPlanSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (schedule is null) return false;
        if (!await _mealTypes.IsActiveAsync(schedule.TenantId, schedule.MealType, ct))
            throw new InvalidOperationException("This schedule uses an inactive meal type. Choose an active type before publishing.");

        schedule.Status = "PUBLISHED";
        schedule.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return true;
    }

    /// <summary>
    /// Deletes a schedule.
    /// </summary>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var schedule = await _db.MealPlanSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (schedule is null) return false;

        _db.MealPlanSchedules.Remove(schedule);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return true;
    }

    private async Task<string> GetTenantCurrencyCodeAsync(Guid tenantId, CancellationToken ct)
    {
        var currencyCode = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(currencyCode)
            || !await _db.IsoCurrencies.AsNoTracking()
                .AnyAsync(currency => currency.Code == currencyCode, ct))
            throw new InvalidOperationException("Configure a supported ISO currency for this tenant before using meal schedules.");
        return currencyCode;
    }

    private static ScheduleDto ToDto(MealPlanSchedule s, string currencyCode) => new(
        s.Id, s.TenantId, currencyCode, s.Name, s.ValidFrom, s.ValidTo,
        s.ActiveDays, s.MealType, s.ShiftPattern,
        s.MenuItems, s.Status, s.CreatedAt
    );
}

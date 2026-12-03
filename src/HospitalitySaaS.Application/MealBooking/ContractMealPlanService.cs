using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

public sealed class ContractMealPlanService
{
    private static readonly string[] DayOrder =
        ["MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY", "SUNDAY"];

    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public ContractMealPlanService(AppDbContext db, TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
    }

    public sealed record ContractMealPlanDto(
        Guid Id, Guid TenantId, string Name, string? Description, string EntityType,
        string BillingMode, decimal CreditLimit, string Currency, decimal AllowanceAmount,
        string? AllowancePeriod, bool AllowExcessCopay, int CutoffHoursBefore,
        int? MealTimesPerWeek, int? MealTimesPerMonth, string ActiveDays,
        bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

    public sealed record SaveContractMealPlanRequest(
        string Name, string? Description, string EntityType, string BillingMode,
        decimal CreditLimit, string Currency, decimal AllowanceAmount,
        string? AllowancePeriod, bool AllowExcessCopay, int CutoffHoursBefore,
        int? MealTimesPerWeek, int? MealTimesPerMonth, string ActiveDays,
        bool IsActive = true);

    public static string? Validate(SaveContractMealPlanRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 100)
            return "Plan name must contain 1 to 100 characters.";
        if (request.Description?.Length > 1000)
            return "Plan description cannot exceed 1000 characters.";
        if (!TryParseEnum<ContractEntityType>(request.EntityType, out _))
            return "Choose Corporate, Family, or Other as the plan type.";
        if (!TryParseBillingMode(request.BillingMode, out var billingMode))
            return "Choose a valid billing mode.";
        if (request.CreditLimit < 0 || billingMode == BillingMode.Postpaid && request.CreditLimit <= 0)
            return "Postpaid plans require a positive credit limit.";
        if (request.AllowanceAmount < 0)
            return "Allowance amount cannot be negative.";
        if (request.AllowancePeriod is not null && !TryParseEnum<AllowancePeriod>(request.AllowancePeriod, out _))
            return "Choose a valid allowance period.";
        if (request.CutoffHoursBefore is < 0 or > 168)
            return "Cut-off must be between 0 and 168 hours.";
        if (request.MealTimesPerWeek is <= 0 || request.MealTimesPerMonth is <= 0)
            return "Meal frequency caps must be positive or left blank.";
        if (string.IsNullOrWhiteSpace(request.Currency)
            || request.Currency.Trim().Length != 3
            || request.Currency.Trim().Any(character => !char.IsAsciiLetter(character)))
            return "Currency must be a three-letter code.";
        if (!TryNormalizeDays(request.ActiveDays, out _))
            return "Select at least one valid active day.";
        return null;
    }

    public async Task<List<ContractMealPlanDto>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        var plans = await _db.ContractMealPlans.AsNoTracking()
            .Where(plan => plan.TenantId == tenantId)
            .OrderBy(plan => plan.Name)
            .ToListAsync(ct);
        return plans.Select(ToDto).ToList();
    }

    public async Task<ContractMealPlanDto> CreateAsync(
        Guid tenantId, SaveContractMealPlanRequest request, CancellationToken ct)
    {
        var currency = await RequireSupportedCurrencyAsync(request.Currency, ct);
        var name = request.Name.Trim();
        if (await _db.ContractMealPlans.AnyAsync(
                plan => plan.TenantId == tenantId && plan.Name.ToLower() == name.ToLower(), ct))
            throw new InvalidOperationException("A contract plan with that name already exists.");

        var plan = new ContractMealPlan
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = name,
            Description = NormalizeDescription(request.Description),
            EntityType = ParseEnum<ContractEntityType>(request.EntityType),
            BillingMode = ParseBillingMode(request.BillingMode),
            CreditLimit = request.CreditLimit,
            Currency = currency,
            AllowanceAmount = request.AllowanceAmount,
            AllowancePeriod = request.AllowancePeriod is null ? null : ParseEnum<AllowancePeriod>(request.AllowancePeriod),
            AllowExcessCopay = request.AllowExcessCopay,
            CutoffHoursBefore = request.CutoffHoursBefore,
            MealTimesPerWeek = request.MealTimesPerWeek,
            MealTimesPerMonth = request.MealTimesPerMonth,
            ActiveDays = NormalizeDays(request.ActiveDays),
            IsActive = request.IsActive,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.ContractMealPlans.Add(plan);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return ToDto(plan);
    }

    public async Task<ContractMealPlanDto?> UpdateAsync(
        Guid tenantId, Guid planId, SaveContractMealPlanRequest request, CancellationToken ct)
    {
        var currency = await RequireSupportedCurrencyAsync(request.Currency, ct);
        var plan = await _db.ContractMealPlans
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId && candidate.Id == planId, ct);
        if (plan is null)
            return null;

        var name = request.Name.Trim();
        if (await _db.ContractMealPlans.AnyAsync(
                candidate => candidate.TenantId == tenantId
                    && candidate.Id != planId
                    && candidate.Name.ToLower() == name.ToLower(), ct))
            throw new InvalidOperationException("A contract plan with that name already exists.");

        plan.Name = name;
        plan.Description = NormalizeDescription(request.Description);
        plan.EntityType = ParseEnum<ContractEntityType>(request.EntityType);
        plan.BillingMode = ParseBillingMode(request.BillingMode);
        plan.CreditLimit = request.CreditLimit;
        plan.Currency = currency;
        plan.AllowanceAmount = request.AllowanceAmount;
        plan.AllowancePeriod = request.AllowancePeriod is null ? null : ParseEnum<AllowancePeriod>(request.AllowancePeriod);
        plan.AllowExcessCopay = request.AllowExcessCopay;
        plan.CutoffHoursBefore = request.CutoffHoursBefore;
        plan.MealTimesPerWeek = request.MealTimesPerWeek;
        plan.MealTimesPerMonth = request.MealTimesPerMonth;
        plan.ActiveDays = NormalizeDays(request.ActiveDays);
        plan.IsActive = request.IsActive;
        plan.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return ToDto(plan);
    }

    public async Task<bool> DeactivateAsync(Guid tenantId, Guid planId, CancellationToken ct)
    {
        var plan = await _db.ContractMealPlans
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId && candidate.Id == planId, ct);
        if (plan is null)
            return false;
        plan.IsActive = false;
        plan.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return true;
    }

    public static bool TryNormalizeDays(string? days, out string normalized)
    {
        var selected = (days ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(day => day.ToUpperInvariant())
            .ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0 || selected.Any(day => !DayOrder.Contains(day, StringComparer.Ordinal)))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = string.Join(',', DayOrder.Where(selected.Contains));
        return true;
    }

    private static string NormalizeDays(string? days)
    {
        TryNormalizeDays(days, out var normalized);
        return normalized;
    }

    private async Task<string> RequireSupportedCurrencyAsync(string? value, CancellationToken ct)
    {
        var currency = value?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(currency)
            || currency.Length != 3
            || !await _db.IsoCurrencies.AsNoTracking().AnyAsync(item => item.Code == currency, ct))
            throw new InvalidOperationException("Select a supported ISO 4217 currency.");
        return currency;
    }

    private static bool TryParseEnum<TEnum>(string? value, out TEnum result)
        where TEnum : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out result) && Enum.IsDefined(result);

    public static bool TryParseBillingMode(string? value, out BillingMode billingMode)
    {
        var normalized = value?.Replace("_", string.Empty, StringComparison.Ordinal);
        return Enum.TryParse(normalized, ignoreCase: true, out billingMode)
            && Enum.IsDefined(billingMode);
    }

    public static string BillingModeName(BillingMode billingMode) =>
        billingMode == BillingMode.PayAsYouEat
            ? "PAY_AS_YOU_EAT"
            : billingMode.ToString().ToUpperInvariant();

    private static BillingMode ParseBillingMode(string value) =>
        TryParseBillingMode(value, out var billingMode)
            ? billingMode
            : throw new InvalidOperationException("Choose a valid billing mode.");

    private static TEnum ParseEnum<TEnum>(string value)
        where TEnum : struct, Enum =>
        Enum.Parse<TEnum>(value, ignoreCase: true);

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static ContractMealPlanDto ToDto(ContractMealPlan plan) => new(
        plan.Id, plan.TenantId, plan.Name, plan.Description,
        plan.EntityType.ToString().ToUpperInvariant(),
        BillingModeName(plan.BillingMode),
        plan.CreditLimit, plan.Currency, plan.AllowanceAmount,
        plan.AllowancePeriod?.ToString().ToUpperInvariant(), plan.AllowExcessCopay,
        plan.CutoffHoursBefore, plan.MealTimesPerWeek, plan.MealTimesPerMonth,
        plan.ActiveDays, plan.IsActive, plan.CreatedAt, plan.UpdatedAt);
}

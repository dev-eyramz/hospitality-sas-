using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Hotel;

public sealed record CreateHotelRatePlanRequest(
    Guid VenueId,
    string Code,
    string Name,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? CancellationPolicyJson,
    string? DepositPolicyJson = null);

public sealed record CreateHotelSeasonalRateRequest(
    Guid RatePlanId,
    Guid RoomTypeId,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo,
    decimal NightlyRate,
    int MinimumNights);

public sealed record UpdateHotelSeasonalRateRequest(
    Guid RoomTypeId,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo,
    decimal NightlyRate,
    int MinimumNights);

public sealed record CreateHotelChargeCodeRequest(
    Guid VenueId,
    Guid GlAccountId,
    string Code,
    string Name,
    HotelChargeCategory Category,
    bool IsTaxable,
    bool RequiresApprovalForAdjustment);

public sealed record CreateHotelChargeRuleRequest(
    Guid VenueId,
    Guid ChargeCodeId,
    HotelChargeRuleType RuleType,
    HotelChargeCalculationType CalculationType,
    HotelChargeCalculationBasis CalculationBasis,
    decimal Rate,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    bool IsInclusive,
    int Sequence);

public sealed class HotelPropertySetupService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public HotelPropertySetupService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<HotelPmsOperationResult> CreateRatePlanAsync(
        CreateHotelRatePlanRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Invalid("No tenant resolved for this request.");
        var code = request.Code?.Trim().ToUpperInvariant() ?? string.Empty;
        var name = request.Name?.Trim() ?? string.Empty;
        if (code.Length is < 1 or > 40 || name.Length is < 1 or > 120 ||
            request.EffectiveTo < request.EffectiveFrom ||
            !TryValidateCancellationPolicy(request.CancellationPolicyJson) ||
            !TryValidateDepositPolicy(request.DepositPolicyJson))
            return Invalid("Rate plan code, name, dates, or cancellation policy are invalid.");

        var venue = await _db.Venues.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.VenueId, ct);
        if (venue is null)
            return NotFound("Venue not found in this tenant.");
        var currency = await _db.TenantFinanceSettings.AsNoTracking()
            .Select(settings => settings.BaseCurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(currency))
            return Invalid("Tenant finance currency is not configured.");
        if (await _db.HotelRatePlans.AnyAsync(plan =>
                plan.VenueId == request.VenueId && plan.Code == code, ct))
            return Conflict("A rate plan with this code already exists at the venue.");

        var ratePlan = new HotelRatePlan
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            Code = code,
            Name = name,
            CurrencyCode = currency,
            CancellationPolicyJson = request.CancellationPolicyJson,
            DepositPolicyJson = request.DepositPolicyJson,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.HotelRatePlans.Add(ratePlan);
        await _db.SaveChangesAsync(ct);
        return Success(ratePlan.Id);
    }

    public async Task<HotelPmsOperationResult> CreateSeasonalRateAsync(
        CreateHotelSeasonalRateRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid)
            return Invalid("No tenant resolved for this request.");
        if (request.EffectiveTo < request.EffectiveFrom ||
            request.NightlyRate < 0 ||
            request.MinimumNights is < 1 or > 365 ||
            decimal.Round(request.NightlyRate, 4) != request.NightlyRate)
            return Invalid("Seasonal rate dates, nightly rate, or minimum nights are invalid.");

        var ratePlan = await _db.HotelRatePlans.AsNoTracking()
            .FirstOrDefaultAsync(plan => plan.Id == request.RatePlanId && plan.IsActive, ct);
        var roomType = await _db.RoomTypes.AsNoTracking()
            .FirstOrDefaultAsync(type => type.Id == request.RoomTypeId && type.IsActive, ct);
        if (ratePlan is null || roomType is null)
            return NotFound("Active rate plan or room type not found.");
        if (ratePlan.VenueId != roomType.VenueId ||
            ratePlan.CurrencyCode != roomType.CurrencyCode ||
            request.EffectiveFrom < ratePlan.EffectiveFrom ||
            request.EffectiveTo > (ratePlan.EffectiveTo ?? DateOnly.MaxValue))
            return Invalid("Rate plan, room type, currency, and rate effective dates must agree.");
        var currencyDecimals = await GetCurrencyDecimalPlacesAsync(ratePlan.CurrencyCode, ct);
        if (decimal.Round(request.NightlyRate, currencyDecimals) != request.NightlyRate)
            return Invalid($"Nightly rate must use at most {currencyDecimals} decimal places for {ratePlan.CurrencyCode}.");
        if (await _db.HotelSeasonalRates.AnyAsync(rate =>
                rate.RatePlanId == request.RatePlanId &&
                rate.RoomTypeId == request.RoomTypeId &&
                rate.EffectiveFrom <= request.EffectiveTo &&
                rate.EffectiveTo >= request.EffectiveFrom, ct))
            return Conflict("A seasonal rate already covers part of that room type and rate-plan date range.");

        var seasonalRate = new HotelSeasonalRate
        {
            Id = Guid.NewGuid(),
            TenantId = ratePlan.TenantId,
            RatePlanId = ratePlan.Id,
            RoomTypeId = roomType.Id,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            NightlyRate = request.NightlyRate,
            CurrencyCode = ratePlan.CurrencyCode,
            MinimumNights = request.MinimumNights,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.HotelSeasonalRates.Add(seasonalRate);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (IsUniqueOrExclusionViolation(exception))
        {
            return Conflict("Another seasonal rate was added for an overlapping date range. Refresh and retry.");
        }
        return Success(seasonalRate.Id);
    }

    public async Task<HotelPmsOperationResult> UpdateSeasonalRateAsync(
        Guid seasonalRateId,
        UpdateHotelSeasonalRateRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid)
            return Invalid("No tenant resolved for this request.");
        if (request.EffectiveTo < request.EffectiveFrom ||
            request.NightlyRate < 0 ||
            request.MinimumNights is < 1 or > 365 ||
            decimal.Round(request.NightlyRate, 4) != request.NightlyRate)
            return Invalid("Seasonal rate dates, nightly rate, or minimum nights are invalid.");

        var seasonalRate = await _db.HotelSeasonalRates
            .FirstOrDefaultAsync(rate => rate.Id == seasonalRateId, ct);
        if (seasonalRate is null)
            return NotFound("Seasonal rate not found.");

        var ratePlan = await _db.HotelRatePlans.AsNoTracking()
            .FirstOrDefaultAsync(plan => plan.Id == seasonalRate.RatePlanId && plan.IsActive, ct);
        var roomType = await _db.RoomTypes.AsNoTracking()
            .FirstOrDefaultAsync(type => type.Id == request.RoomTypeId && type.IsActive, ct);
        if (ratePlan is null || roomType is null)
            return NotFound("Active rate plan or room type not found.");
        if (ratePlan.VenueId != roomType.VenueId ||
            ratePlan.CurrencyCode != roomType.CurrencyCode ||
            request.EffectiveFrom < ratePlan.EffectiveFrom ||
            request.EffectiveTo > (ratePlan.EffectiveTo ?? DateOnly.MaxValue))
            return Invalid("Rate plan, room type, currency, and rate effective dates must agree.");

        var currencyDecimals = await GetCurrencyDecimalPlacesAsync(ratePlan.CurrencyCode, ct);
        if (decimal.Round(request.NightlyRate, currencyDecimals) != request.NightlyRate)
            return Invalid($"Nightly rate must use at most {currencyDecimals} decimal places for {ratePlan.CurrencyCode}.");
        if (await _db.HotelSeasonalRates.AnyAsync(rate =>
                rate.Id != seasonalRateId &&
                rate.RatePlanId == seasonalRate.RatePlanId &&
                rate.RoomTypeId == request.RoomTypeId &&
                rate.EffectiveFrom <= request.EffectiveTo &&
                rate.EffectiveTo >= request.EffectiveFrom, ct))
            return Conflict("A seasonal rate already covers part of that room type and rate-plan date range.");

        seasonalRate.RoomTypeId = request.RoomTypeId;
        seasonalRate.EffectiveFrom = request.EffectiveFrom;
        seasonalRate.EffectiveTo = request.EffectiveTo;
        seasonalRate.NightlyRate = request.NightlyRate;
        seasonalRate.MinimumNights = request.MinimumNights;

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (IsUniqueOrExclusionViolation(exception))
        {
            return Conflict("Another seasonal rate was added for an overlapping date range. Refresh and retry.");
        }
        return Success(seasonalRate.Id);
    }

    public async Task<HotelPmsOperationResult> DeleteSeasonalRateAsync(
        Guid seasonalRateId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid)
            return Invalid("No tenant resolved for this request.");

        var seasonalRate = await _db.HotelSeasonalRates
            .FirstOrDefaultAsync(rate => rate.Id == seasonalRateId, ct);
        if (seasonalRate is null)
            return NotFound("Seasonal rate not found.");

        _db.HotelSeasonalRates.Remove(seasonalRate);
        await _db.SaveChangesAsync(ct);
        return Success(seasonalRateId);
    }

    public async Task<HotelPmsOperationResult> CreateChargeCodeAsync(
        CreateHotelChargeCodeRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Invalid("No tenant resolved for this request.");
        var code = request.Code?.Trim().ToUpperInvariant() ?? string.Empty;
        var name = request.Name?.Trim() ?? string.Empty;
        if (code.Length is < 1 or > 40 || name.Length is < 1 or > 120 ||
            !Enum.IsDefined(request.Category))
            return Invalid("Charge code, name, or category is invalid.");

        var venueExists = await _db.Venues.AnyAsync(venue => venue.Id == request.VenueId, ct);
        if (!venueExists)
            return NotFound("Venue not found in this tenant.");
        var account = await _db.ChartOfAccounts.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == request.GlAccountId && item.IsActive, ct);
        if (account is null)
            return NotFound("Active GL account not found.");
        var expectedAccountType = request.Category is HotelChargeCategory.Tax or HotelChargeCategory.DepositLiability
            ? "Liability"
            : "Revenue";
        if (account.AccountType != expectedAccountType || account.NormalBalance != "Credit" ||
            account.VenueId is not null && account.VenueId != request.VenueId)
            return Invalid($"{request.Category} charge codes require an active {expectedAccountType} account with a credit normal balance at this venue.");
        if (await _db.HotelChargeCodes.AnyAsync(item =>
                item.VenueId == request.VenueId && item.Code == code, ct))
            return Conflict("A charge code with this code already exists at the venue.");

        var chargeCode = new HotelChargeCode
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            GlAccountId = request.GlAccountId,
            Code = code,
            Name = name,
            Category = request.Category,
            IsTaxable = request.IsTaxable,
            RequiresApprovalForAdjustment = request.RequiresApprovalForAdjustment,
            IsActive = true
        };
        _db.HotelChargeCodes.Add(chargeCode);
        await _db.SaveChangesAsync(ct);
        return Success(chargeCode.Id);
    }

    public async Task<HotelPmsOperationResult> CreateChargeRuleAsync(
        CreateHotelChargeRuleRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid)
            return Invalid("No tenant resolved for this request.");
        if (request.EffectiveTo < request.EffectiveFrom ||
            request.Rate < 0 ||
            request.Sequence < 1 ||
            !Enum.IsDefined(request.RuleType) ||
            !Enum.IsDefined(request.CalculationType) ||
            !Enum.IsDefined(request.CalculationBasis) ||
            request.CalculationType == HotelChargeCalculationType.Percentage && request.Rate > 100)
            return Invalid("Charge rule dates, type, rate, or sequence are invalid.");

        var code = await _db.HotelChargeCodes.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == request.ChargeCodeId &&
                                         item.VenueId == request.VenueId &&
                                         item.IsActive, ct);
        if (code is null)
            return NotFound("Active charge code not found at this venue.");
        var expectedCategory = request.RuleType == HotelChargeRuleType.Tax
            ? HotelChargeCategory.Tax
            : HotelChargeCategory.ServiceCharge;
        if (code.Category != expectedCategory)
            return Invalid($"{request.RuleType} rules can only be assigned to {expectedCategory} charge codes.");
        var currencyDecimals = await GetCurrencyDecimalPlacesAsync(code.TenantId, ct);
        if (request.CalculationType == HotelChargeCalculationType.FixedPerNight &&
            decimal.Round(request.Rate, currencyDecimals) != request.Rate)
            return Invalid($"Fixed charge must use at most {currencyDecimals} decimal places for the tenant currency.");
        if (await _db.HotelChargeRules.AnyAsync(rule =>
                rule.ChargeCodeId == request.ChargeCodeId && rule.IsActive &&
                rule.EffectiveFrom <= (request.EffectiveTo ?? DateOnly.MaxValue) &&
                (rule.EffectiveTo == null || rule.EffectiveTo >= request.EffectiveFrom), ct))
            return Conflict("An active rule already covers part of this charge code's effective period.");

        var chargeRule = new HotelChargeRule
        {
            Id = Guid.NewGuid(),
            TenantId = code.TenantId,
            VenueId = request.VenueId,
            ChargeCodeId = code.Id,
            RuleType = request.RuleType,
            CalculationType = request.CalculationType,
            CalculationBasis = request.CalculationBasis,
            Rate = request.Rate,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            IsInclusive = request.IsInclusive,
            IsActive = true,
            Sequence = request.Sequence
        };
        _db.HotelChargeRules.Add(chargeRule);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (IsUniqueOrExclusionViolation(exception))
        {
            return Conflict("Another active charge rule was added for an overlapping date range.");
        }
        return Success(chargeRule.Id);
    }

    private async Task<int> GetCurrencyDecimalPlacesAsync(Guid tenantId, CancellationToken ct)
    {
        var currencyCode = await _db.TenantFinanceSettings.AsNoTracking()
            .Where(settings => settings.TenantId == tenantId)
            .Select(settings => settings.BaseCurrencyCode)
            .FirstOrDefaultAsync(ct);
        var minorUnits = await _db.IsoCurrencies.AsNoTracking()
            .Where(currency => currency.Code == currencyCode)
            .Select(currency => currency.MinorUnits)
            .FirstOrDefaultAsync(ct);
        if (!int.TryParse(minorUnits, out var decimalPlaces) || decimalPlaces is < 0 or > 4)
            throw new InvalidOperationException($"Currency precision is not configured for {currencyCode}.");
        return decimalPlaces;
    }

    private async Task<int> GetCurrencyDecimalPlacesAsync(string currencyCode, CancellationToken ct)
    {
        var minorUnits = await _db.IsoCurrencies.AsNoTracking()
            .Where(currency => currency.Code == currencyCode)
            .Select(currency => currency.MinorUnits)
            .FirstOrDefaultAsync(ct);
        if (!int.TryParse(minorUnits, out var decimalPlaces) || decimalPlaces is < 0 or > 4)
            throw new InvalidOperationException($"Currency precision is not configured for {currencyCode}.");
        return decimalPlaces;
    }

    internal static bool TryValidateCancellationPolicy(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return true;
        try
        {
            var policy = JsonSerializer.Deserialize<HotelCancellationPolicy>(json, PolicyJsonOptions);
            return policy is not null &&
                   policy.Version == 1 &&
                   policy.FreeCancellationDaysBeforeCheckIn is >= 0 and <= 365 &&
                   IsValidFeeRule(policy.CancellationFee) &&
                   IsValidFeeRule(policy.NoShowFee);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryValidateDepositPolicy(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return true;
        try
        {
            var policy = JsonSerializer.Deserialize<HotelDepositPolicy>(json, PolicyJsonOptions);
            return policy is not null &&
                   policy.Version == 1 &&
                   policy.Amount > 0 &&
                   policy.Amount <= 9_999_999_999.9999m &&
                   (policy.CalculationType switch
                   {
                       "Fixed" => decimal.Round(policy.Amount, 4) == policy.Amount,
                       "PercentageOfStay" => policy.Amount <= 100,
                       _ => false
                   }) &&
                   (policy.CollectionTiming switch
                   {
                       "AtBooking" or "AtCheckIn" => policy.DueDaysBeforeCheckIn is null,
                       "DaysBeforeCheckIn" => policy.DueDaysBeforeCheckIn is >= 0 and <= 365,
                       _ => false
                   });
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static HotelCancellationPolicy? DeserializeCancellationPolicy(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<HotelCancellationPolicy>(json, PolicyJsonOptions);

    internal static HotelDepositPolicy? DeserializeDepositPolicy(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<HotelDepositPolicy>(json, PolicyJsonOptions);

    private static bool IsValidFeeRule(HotelFeeRule? rule)
    {
        if (rule is null)
            return true;
        return rule.Type switch
        {
            "Fixed" => rule.Amount is > 0 && rule.Amount <= 9_999_999_999.9999m &&
                       decimal.Round(rule.Amount.Value, 4) == rule.Amount.Value,
            "PercentageOfStay" => rule.Amount is > 0 and <= 100,
            "FirstNight" or "FullStay" => rule.Amount is null,
            _ => false
        };
    }

    private static readonly JsonSerializerOptions PolicyJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    internal sealed record HotelCancellationPolicy(
        int Version,
        int FreeCancellationDaysBeforeCheckIn,
        HotelFeeRule? CancellationFee,
        HotelFeeRule? NoShowFee);

    internal sealed record HotelFeeRule(string Type, decimal? Amount);

    internal sealed record HotelDepositPolicy(
        int Version,
        string CalculationType,
        decimal Amount,
        string CollectionTiming,
        int? DueDaysBeforeCheckIn);

    private static bool IsUniqueOrExclusionViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ExclusionViolation
        };

    private static HotelPmsOperationResult Success(Guid id) => new(true, null, id);
    private static HotelPmsOperationResult Invalid(string error) => new(false, error, Invalid: true);
    private static HotelPmsOperationResult NotFound(string error) => new(false, error, NotFound: true);
    private static HotelPmsOperationResult Conflict(string error) => new(false, error);
}

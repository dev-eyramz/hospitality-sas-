using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Hotel;

public sealed record HotelDepositAccountingMappingDto(
    Guid VenueId,
    Guid AssetAccountId,
    Guid DepositLiabilityChargeCodeId,
    DateTimeOffset UpdatedAt);

public sealed record HotelDepositAccountingSetupDto(
    Guid VenueId,
    HotelDepositAccountingMappingDto? Mapping,
    Guid? SuggestedAssetAccountId);

public sealed record SaveHotelDepositAccountingMappingRequest(
    Guid VenueId,
    Guid AssetAccountId,
    Guid DepositLiabilityChargeCodeId);

public sealed record HotelDepositAccountingMappingResult(
    bool Success,
    string? Error,
    HotelDepositAccountingMappingDto? Mapping = null);

public sealed class HotelDepositAccountingService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public HotelDepositAccountingService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<HotelDepositAccountingMappingDto?> GetMappingAsync(
        Guid venueId,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var mapping = await _db.HotelDepositAccountingMappings.AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.VenueId == venueId, ct);
        return mapping is null ? null : ToDto(mapping);
    }

    public async Task<HotelDepositAccountingSetupDto> GetSetupAsync(
        Guid venueId,
        CancellationToken ct)
    {
        var mapping = await GetMappingAsync(venueId, ct);
        var paymentMapping = await _db.TenantPaymentAccountMappings.AsNoTracking()
            .FirstOrDefaultAsync(ct);
        return new HotelDepositAccountingSetupDto(
            venueId, mapping, paymentMapping?.CollectionAssetAccountId);
    }

    public async Task<(HotelDepositAccountingMappingDto? Mapping, string? Error)> GetConfiguredMappingAsync(
        Guid venueId,
        string currencyCode,
        CancellationToken ct)
    {
        var mapping = await GetMappingAsync(venueId, ct);
        if (mapping is null)
            return (null, "Configure the hotel deposit accounting accounts for this venue before collecting booking deposits.");

        var tenantId = RequireTenantId();
        var error = await ValidateAccountsAsync(
            tenantId, venueId, mapping.AssetAccountId, mapping.DepositLiabilityChargeCodeId, ct);
        if (error is not null)
            return (null, error);

        var financeSettings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (financeSettings is null)
            return (null, "Initialize tenant Finance settings before collecting hotel booking deposits.");
        if (!string.Equals(
                financeSettings.BaseCurrencyCode,
                currencyCode.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return (null, $"Hotel deposit currency must match the tenant Finance base currency ({financeSettings.BaseCurrencyCode}) for accounting.");

        var (timeZone, timeZoneError) = await HotelVenueTimeZoneResolver.ResolveAsync(_db, venueId, ct);
        if (timeZone is null)
            return (null, timeZoneError ?? "The hotel venue time zone could not be resolved.");
        var businessDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone).DateTime);
        var hasOpenPeriod = await _db.AccountingPeriods.AsNoTracking()
            .AnyAsync(period => period.Status == "Open"
                && period.PeriodStart <= businessDate
                && period.PeriodEnd >= businessDate, ct);
        return hasOpenPeriod
            ? (mapping, null)
            : (null, "Open a Finance accounting period for the venue's current business date before collecting hotel booking deposits.");
    }

    public async Task<HotelDepositAccountingMappingResult> SaveMappingAsync(
        SaveHotelDepositAccountingMappingRequest request,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        if (request.VenueId == Guid.Empty || request.AssetAccountId == Guid.Empty
            || request.DepositLiabilityChargeCodeId == Guid.Empty)
            return Invalid("Select a hotel venue, deposit clearing asset, and deposit liability charge code.");

        var venueExists = await _db.Venues.AsNoTracking()
            .AnyAsync(venue => venue.Id == request.VenueId && venue.TenantId == tenantId, ct);
        if (!venueExists)
            return Invalid("The selected venue does not belong to this tenant.");

        var validationError = await ValidateAccountsAsync(
            tenantId, request.VenueId, request.AssetAccountId, request.DepositLiabilityChargeCodeId, ct);
        if (validationError is not null)
            return Invalid(validationError);

        var mapping = await _db.HotelDepositAccountingMappings
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.VenueId == request.VenueId, ct);
        if (mapping is null)
        {
            mapping = new HotelDepositAccountingMapping
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                VenueId = request.VenueId
            };
            _db.HotelDepositAccountingMappings.Add(mapping);
        }

        mapping.AssetAccountId = request.AssetAccountId;
        mapping.DepositLiabilityChargeCodeId = request.DepositLiabilityChargeCodeId;
        mapping.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return new(true, null, ToDto(mapping));
    }

    private async Task<string?> ValidateAccountsAsync(
        Guid tenantId,
        Guid venueId,
        Guid assetAccountId,
        Guid liabilityChargeCodeId,
        CancellationToken ct)
    {
        var assetExists = await _db.ChartOfAccounts.AsNoTracking()
            .AnyAsync(account => account.Id == assetAccountId
                && account.TenantId == tenantId
                && account.IsActive
                && account.AccountType == "Asset"
                && account.NormalBalance == "Debit"
                && (account.VenueId == null || account.VenueId == venueId), ct);
        if (!assetExists)
            return "The deposit clearing account must be an active debit-normal Asset account at the selected venue or tenant level.";

        var liabilityCode = await _db.HotelChargeCodes.AsNoTracking()
            .Where(code => code.Id == liabilityChargeCodeId
                && code.TenantId == tenantId
                && code.VenueId == venueId
                && code.IsActive
                && code.Category == HotelChargeCategory.DepositLiability)
            .Select(code => code.GlAccountId)
            .FirstOrDefaultAsync(ct);
        if (liabilityCode == Guid.Empty)
            return "Select an active DepositLiability charge code for this venue.";

        var liabilityAccountExists = await _db.ChartOfAccounts.AsNoTracking()
            .AnyAsync(account => account.Id == liabilityCode
                && account.TenantId == tenantId
                && account.IsActive
                && account.AccountType == "Liability"
                && account.NormalBalance == "Credit"
                && (account.VenueId == null || account.VenueId == venueId), ct);
        return liabilityAccountExists
            ? null
            : "The deposit liability charge code must map to an active credit-normal Liability account.";
    }

    private Guid RequireTenantId() =>
        _tenantContext.TenantId ?? throw new InvalidOperationException("No tenant resolved for this request.");

    private static HotelDepositAccountingMappingDto ToDto(HotelDepositAccountingMapping mapping) =>
        new(mapping.VenueId, mapping.AssetAccountId, mapping.DepositLiabilityChargeCodeId, mapping.UpdatedAt);

    private static HotelDepositAccountingMappingResult Invalid(string error) =>
        new(false, error);
}

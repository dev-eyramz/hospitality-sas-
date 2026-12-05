using System.Text.Json;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Reservations;

public sealed record BookingCollectionDetails(
    string Channel,
    string? PartnerCode,
    string? AccountNumber,
    string? AccountName,
    string? Email,
    string? Narration,
    int ExpiryDateMonth,
    int ExpiryDateYear,
    string? Cvv);

public sealed record BookingCollectionOptions(
    string Provider,
    IReadOnlyList<PaymentPartner> Partners,
    bool SupportsHostedCardCheckout);

public sealed record BookingPaymentStartResult(
    bool Success,
    string? Error,
    Guid? BookingId = null,
    Guid? PaymentAttemptId = null,
    decimal Amount = 0,
    string? Currency = null,
    string? ClientSecret = null,
    string? RedirectHtml = null,
    string? Status = null);

public sealed record BookingPaymentSettingsDto(
    bool TableDepositEnabled,
    string TableDepositCalculationType,
    decimal TableDepositValue,
    string TableNoShowFeeCalculationType,
    decimal TableNoShowFeeValue,
    int PaymentHoldMinutes);

public sealed record ReservationPackageItemInput(
    Guid MenuItemId,
    int Quantity,
    string QuantityBasis);

public sealed record SaveReservationServicePackageRequest(
    Guid? Id,
    Guid VenueId,
    string Name,
    string? Description,
    decimal Price,
    string PricingBasis,
    string CurrencyCode,
    bool IsActive,
    IReadOnlyList<ReservationPackageItemInput> Items);

public sealed record ReservationPackageItemDto(
    Guid MenuItemId,
    string Name,
    int Quantity,
    string QuantityBasis);

public sealed record ReservationServicePackageDto(
    Guid Id,
    Guid VenueId,
    string Name,
    string? Description,
    decimal Price,
    string PricingBasis,
    string CurrencyCode,
    bool IsActive,
    IReadOnlyList<ReservationPackageItemDto> Items);

public sealed class BookingPaymentService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly HotelDepositAccountingService _hotelDepositAccounting;
    private readonly HotelFolioService _hotelFolioService;
    private readonly PaymentAccountingService? _paymentAccountingService;
    private readonly IDataProtector _accountNumberProtector;

    public BookingPaymentService(
        AppDbContext db,
        ITenantContext tenantContext,
        IPaymentGatewayFactory gatewayFactory,
        HotelDepositAccountingService hotelDepositAccounting,
        HotelFolioService hotelFolioService,
        IDataProtectionProvider dataProtectionProvider,
        PaymentAccountingService? paymentAccountingService = null)
    {
        _db = db;
        _tenantContext = tenantContext;
        _gatewayFactory = gatewayFactory;
        _hotelDepositAccounting = hotelDepositAccounting;
        _hotelFolioService = hotelFolioService;
        _paymentAccountingService = paymentAccountingService;
        _accountNumberProtector = dataProtectionProvider.CreateProtector("HospitalitySaaS.BookingPayments.AccountNumber.v1");
    }

    public async Task<BookingPaymentSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var settings = await _db.TenantBookingPaymentSettings.AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId, ct);
        return settings is null
            ? new BookingPaymentSettingsDto(false, "Percentage", 50m, "Percentage", 0m, 15)
            : ToDto(settings);
    }

    public async Task<(bool Success, string? Error)> SaveSettingsAsync(
        BookingPaymentSettingsDto request,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var depositCalculationType = NormalizeCalculationType(request.TableDepositCalculationType);
        var noShowCalculationType = NormalizeCalculationType(request.TableNoShowFeeCalculationType);
        if (depositCalculationType is null || noShowCalculationType is null)
            return (false, "Calculation type must be Fixed or Percentage.");
        if (request.TableDepositValue < 0 || request.TableNoShowFeeValue < 0
            || depositCalculationType == "Percentage" && request.TableDepositValue > 100
            || noShowCalculationType == "Percentage" && request.TableNoShowFeeValue > 100)
            return (false, "Percentage values must be between 0 and 100; fixed values cannot be negative.");
        if (request.PaymentHoldMinutes is < 1 or > 1440)
            return (false, "Payment hold duration must be between 1 and 1440 minutes.");

        var settings = await _db.TenantBookingPaymentSettings
            .FirstOrDefaultAsync(item => item.TenantId == tenantId, ct);
        if (settings is null)
        {
            settings = new TenantBookingPaymentSettings { TenantId = tenantId };
            _db.TenantBookingPaymentSettings.Add(settings);
        }

        settings.TableDepositEnabled = request.TableDepositEnabled;
        settings.TableDepositCalculationType = depositCalculationType;
        settings.TableDepositValue = request.TableDepositValue;
        settings.TableNoShowFeeCalculationType = noShowCalculationType;
        settings.TableNoShowFeeValue = request.TableNoShowFeeValue;
        settings.PaymentHoldMinutes = request.PaymentHoldMinutes;
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<IReadOnlyList<ReservationServicePackageDto>> ListPackagesAsync(
        Guid venueId,
        bool activeOnly,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var packages = await _db.ReservationServicePackages.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.VenueId == venueId
                && (!activeOnly || item.IsActive))
            .OrderBy(item => item.Name)
            .ToListAsync(ct);
        var packageIds = packages.Select(item => item.Id).ToList();
        var items = await (
            from packageItem in _db.ReservationServicePackageItems.AsNoTracking()
            join menuItem in _db.MenuItems.AsNoTracking() on packageItem.MenuItemId equals menuItem.Id
            where packageItem.TenantId == tenantId && packageIds.Contains(packageItem.PackageId)
            orderby menuItem.Name
            select new
            {
                packageItem.PackageId,
                packageItem.MenuItemId,
                menuItem.Name,
                packageItem.Quantity,
                packageItem.QuantityBasis
            }).ToListAsync(ct);

        return packages.Select(package => new ReservationServicePackageDto(
            package.Id,
            package.VenueId,
            package.Name,
            package.Description,
            package.Price,
            package.PricingBasis,
            package.CurrencyCode,
            package.IsActive,
            items.Where(item => item.PackageId == package.Id)
                .Select(item => new ReservationPackageItemDto(
                    item.MenuItemId, item.Name, item.Quantity, item.QuantityBasis))
                .ToList())).ToList();
    }

    public async Task<(bool Success, string? Error, Guid? PackageId)> SavePackageAsync(
        SaveReservationServicePackageRequest request,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var name = request.Name.Trim();
        var pricingBasis = request.PricingBasis.Trim();
        var currency = request.CurrencyCode.Trim().ToUpperInvariant();
        if (request.VenueId == Guid.Empty || name.Length is < 1 or > 120)
            return (false, "Select a venue and provide a package name.", null);
        if (request.Price < 0 || decimal.Round(request.Price, 2) != request.Price)
            return (false, "Package price must be non-negative with no more than two decimal places.", null);
        if (pricingBasis is not ("PerGuest" or "PerBooking"))
            return (false, "Pricing basis must be PerGuest or PerBooking.", null);
        if (currency.Length != 3 || !await _db.IsoCurrencies.AsNoTracking()
            .AnyAsync(item => item.Code == currency, ct))
            return (false, "Choose a supported three-letter currency.", null);

        var venueExists = await _db.Venues.AsNoTracking()
            .AnyAsync(item => item.Id == request.VenueId && item.TenantId == tenantId && item.IsActive, ct);
        if (!venueExists)
            return (false, "Venue not found or unavailable.", null);

        var duplicateName = await _db.ReservationServicePackages.AnyAsync(item =>
            item.TenantId == tenantId && item.VenueId == request.VenueId
            && item.Name == name && item.Id != request.Id, ct);
        if (duplicateName)
            return (false, "A package with this name already exists for the venue.", null);

        if (request.Items is null)
            return (false, "Package items are required; use an empty list for a table-only package.", null);
        if (request.Items.Select(item => item.MenuItemId).Distinct().Count() != request.Items.Count)
            return (false, "A menu item can only be included once in a package.", null);
        if (request.Items.Any(item => item.Quantity is < 1 or > 100
            || item.QuantityBasis is not ("PerGuest" or "PerBooking")))
            return (false, "Each included item needs a quantity from 1 to 100 and a valid quantity basis.", null);

        var menuItemIds = request.Items.Select(item => item.MenuItemId).ToList();
        var matchingMenuItemCount = await _db.MenuItems.AsNoTracking()
            .CountAsync(item => item.TenantId == tenantId && item.VenueId == request.VenueId
                && item.IsActive && menuItemIds.Contains(item.Id), ct);
        if (matchingMenuItemCount != menuItemIds.Count)
            return (false, "All included items must be active catalog items from the selected venue.", null);

        ReservationServicePackage? package = null;
        if (request.Id is Guid packageId)
        {
            package = await _db.ReservationServicePackages
                .FirstOrDefaultAsync(item => item.Id == packageId && item.TenantId == tenantId, ct);
            if (package is null)
                return (false, "Reservation package not found.", null);
            if (package.VenueId != request.VenueId)
                return (false, "A package cannot be moved to another venue.", null);
        }
        else
        {
            package = new ReservationServicePackage
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                VenueId = request.VenueId,
                CreatedAt = DateTimeOffset.UtcNow
            };
            _db.ReservationServicePackages.Add(package);
        }

        package.Name = name;
        package.Description = request.Description?.Trim();
        package.Price = request.Price;
        package.PricingBasis = pricingBasis;
        package.CurrencyCode = currency;
        package.IsActive = request.IsActive;
        package.UpdatedAt = DateTimeOffset.UtcNow;

        var oldItems = await _db.ReservationServicePackageItems
            .Where(item => item.TenantId == tenantId && item.PackageId == package.Id).ToListAsync(ct);
        _db.ReservationServicePackageItems.RemoveRange(oldItems);
        _db.ReservationServicePackageItems.AddRange(request.Items.Select(item => new ReservationServicePackageItem
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PackageId = package.Id,
            MenuItemId = item.MenuItemId,
            Quantity = item.Quantity,
            QuantityBasis = item.QuantityBasis
        }));
        await _db.SaveChangesAsync(ct);
        return (true, null, package.Id);
    }

    public async Task<BookingCollectionOptions?> GetCollectionOptionsAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return null;
        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var partners = (await gateway.GetPartnersAsync("GH0233", false, ct))
            .Where(item => item.AccountType.Equals("momo", StringComparison.OrdinalIgnoreCase)
                || item.AccountType.Equals("card", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new BookingCollectionOptions(
            gateway.GetType().Name.Replace("PaymentGateway", string.Empty),
            partners,
            gateway is PaystackPaymentGateway);
    }

    public async Task<BookingPaymentStartResult> StartTableReservationPaymentAsync(
        Guid reservationId,
        Guid? packageId,
        BookingCollectionDetails? collectionDetails,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var reservation = await _db.Reservations
            .FirstOrDefaultAsync(item => item.Id == reservationId && item.TenantId == tenantId, ct);
        if (reservation is null)
            return new(false, "Reservation not found.", reservationId);
        if (reservation.Status != ReservationStatus.Requested)
            return new(false, $"Cannot start payment for a reservation in status {reservation.Status}.", reservationId);

        var settings = await LoadSettingsAsync(tenantId, ct);
        if (settings.TableDepositEnabled && packageId is null)
        {
            reservation.Status = ReservationStatus.Cancelled;
            reservation.CancelledAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return new(false, "Choose a service package before requesting a deposit.", reservationId);
        }

        ReservationServicePackage? package = null;
        decimal serviceTotal = 0;
        string? snapshotJson = null;
        if (packageId is Guid selectedPackageId)
        {
            package = await _db.ReservationServicePackages
                .FirstOrDefaultAsync(item => item.Id == selectedPackageId
                    && item.TenantId == tenantId && item.VenueId == reservation.VenueId && item.IsActive, ct);
            if (package is null)
                return new(false, "Choose an active package for this venue.", reservationId);

            var packageItems = await (
                from packageItem in _db.ReservationServicePackageItems.AsNoTracking()
                join menuItem in _db.MenuItems.AsNoTracking() on packageItem.MenuItemId equals menuItem.Id
                where packageItem.TenantId == tenantId && packageItem.PackageId == package.Id
                select new
                {
                    packageItem.MenuItemId,
                    menuItem.Name,
                    packageItem.Quantity,
                    packageItem.QuantityBasis
                }).ToListAsync(ct);
            serviceTotal = decimal.Round(package.Price
                * (package.PricingBasis == "PerGuest" ? reservation.PartySize : 1), 2);
            snapshotJson = JsonSerializer.Serialize(new
            {
                package.Id,
                package.Name,
                package.Description,
                package.Price,
                package.PricingBasis,
                package.CurrencyCode,
                Items = packageItems
            });
        }

        var venue = await _db.Venues.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == reservation.VenueId && item.TenantId == tenantId, ct);
        var tenant = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tenantId, ct);
        var configuredCurrency = (venue?.CurrencyCode ?? tenant?.CurrencyCode)?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(configuredCurrency)
            || !await _db.IsoCurrencies.AsNoTracking().AnyAsync(item => item.Code == configuredCurrency, ct))
            return new(false, "A supported currency must be configured for this venue or tenant.", reservationId);
        if (package is not null && !string.Equals(package.CurrencyCode, configuredCurrency, StringComparison.OrdinalIgnoreCase))
            return new(false, "Package currency does not match the booking currency.", reservationId);
        var currency = configuredCurrency;

        var depositAmount = settings.TableDepositEnabled
            ? CalculateAmount(settings.TableDepositCalculationType, settings.TableDepositValue, serviceTotal)
            : 0m;
        if (depositAmount > serviceTotal)
            depositAmount = serviceTotal;
        if (settings.TableDepositEnabled && depositAmount <= 0)
            return new(false, "The selected package and deposit settings produce no payable deposit.", reservationId);
        if (settings.TableDepositEnabled && _paymentAccountingService is not null)
        {
            var accountingError = await _paymentAccountingService.ValidateTableReservationDepositSetupAsync(currency, ct);
            if (accountingError is not null)
                return new(false, accountingError, reservationId);
        }

        reservation.ServicePackageId = package?.Id;
        reservation.ServicePackageSnapshotJson = snapshotJson;
        reservation.ServiceTotal = serviceTotal;
        reservation.DepositRequiredAmount = depositAmount;
        reservation.NoShowFeeAmount = CalculateAmount(
            settings.TableNoShowFeeCalculationType, settings.TableNoShowFeeValue, depositAmount);
        if (reservation.NoShowFeeAmount > depositAmount)
            reservation.NoShowFeeAmount = depositAmount;

        if (!settings.TableDepositEnabled)
        {
            await _db.SaveChangesAsync(ct);
            return new(true, null, reservation.Id, Amount: 0, Currency: currency, Status: "Requested");
        }
        if (collectionDetails is null)
        {
            reservation.Status = ReservationStatus.Cancelled;
            reservation.CancelledAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return new(false, "A payment method is required to secure this reservation.", reservationId);
        }

        var holdExpiresAt = DateTimeOffset.UtcNow.AddMinutes(settings.PaymentHoldMinutes);
        reservation.Status = ReservationStatus.PaymentPending;
        reservation.PaymentHoldExpiresAt = holdExpiresAt;
        var attempt = new BookingPaymentAttempt
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = reservation.VenueId,
            BookingType = BookingPaymentType.TableReservation,
            ReservationId = reservation.Id,
            Channel = collectionDetails.Channel,
            PartnerCode = collectionDetails.PartnerCode,
            AccountNumberProtected = IsMobileMoney(collectionDetails.Channel)
                && !string.IsNullOrWhiteSpace(collectionDetails.AccountNumber)
                    ? _accountNumberProtector.Protect(collectionDetails.AccountNumber.Trim())
                    : null,
            AccountName = collectionDetails.AccountName?.Trim(),
            Amount = depositAmount,
            CurrencyCode = currency,
            Status = BookingPaymentAttemptStatus.Pending,
            HoldExpiresAt = holdExpiresAt,
            NoShowFeeAmount = CalculateAttemptNoShowFee(reservation, depositAmount),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.BookingPaymentAttempts.Add(attempt);
        await _db.SaveChangesAsync(ct);
        return await InitiateCollectionAsync(attempt, collectionDetails, venue, tenant, ct);
    }

    public async Task<BookingPaymentStartResult> StartHotelDepositPaymentAsync(
        Guid reservationId,
        BookingCollectionDetails? collectionDetails,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var reservation = await _db.HotelReservations
            .FirstOrDefaultAsync(item => item.Id == reservationId && item.TenantId == tenantId, ct);
        if (reservation is null)
            return new(false, "Hotel reservation not found.", reservationId);
        var amount = decimal.Round(reservation.DepositRequiredAmount - reservation.DepositCollectedAmount, 2);
        if (amount <= 0)
            return new(true, null, reservationId, Amount: 0, Currency: reservation.CurrencyCode, Status: reservation.Status);
        if (reservation.Status != "Reserved")
            return new(false, $"Cannot collect a deposit for a reservation in status {reservation.Status}.", reservationId);
        if (collectionDetails is null)
        {
            reservation.Status = "Cancelled";
            reservation.CancelledAt = DateTimeOffset.UtcNow;
            reservation.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return new(false, "A payment method is required to secure this hotel reservation deposit.", reservationId);
        }

        var venue = await _db.Venues.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == reservation.VenueId && item.TenantId == tenantId, ct);
        var tenant = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tenantId, ct);
        var currency = reservation.CurrencyCode.Trim().ToUpperInvariant();
        if (venue is null || tenant is null
            || !await _db.IsoCurrencies.AsNoTracking().AnyAsync(item => item.Code == currency, ct))
            return new(false, "Hotel venue and supported currency configuration are required.", reservationId);
        var accounting = await _hotelDepositAccounting.GetConfiguredMappingAsync(
            reservation.VenueId, currency, ct);
        if (accounting.Mapping is null)
        {
            reservation.Status = "Cancelled";
            reservation.CancelledAt = DateTimeOffset.UtcNow;
            reservation.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return new(false, accounting.Error, reservationId, Status: reservation.Status);
        }

        var settings = await LoadSettingsAsync(tenantId, ct);
        var holdExpiresAt = DateTimeOffset.UtcNow.AddMinutes(settings.PaymentHoldMinutes);
        reservation.Status = "PaymentPending";
        reservation.PaymentHoldExpiresAt = holdExpiresAt;
        var attempt = new BookingPaymentAttempt
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = reservation.VenueId,
            BookingType = BookingPaymentType.HotelReservation,
            HotelReservationId = reservation.Id,
            Channel = collectionDetails.Channel,
            PartnerCode = collectionDetails.PartnerCode,
            AccountNumberProtected = IsMobileMoney(collectionDetails.Channel)
                && !string.IsNullOrWhiteSpace(collectionDetails.AccountNumber)
                    ? _accountNumberProtector.Protect(collectionDetails.AccountNumber.Trim())
                    : null,
            AccountName = collectionDetails.AccountName?.Trim(),
            Amount = amount,
            CurrencyCode = currency,
            Status = BookingPaymentAttemptStatus.Pending,
            HoldExpiresAt = holdExpiresAt,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.BookingPaymentAttempts.Add(attempt);
        await _db.SaveChangesAsync(ct);
        return await InitiateCollectionAsync(attempt, collectionDetails, venue, tenant, ct);
    }

    public async Task<BookingPaymentStartResult> HandlePaymentEventAsync(
        PaymentWebhookEvent paymentEvent,
        CancellationToken ct)
    {
        var attempt = await _db.BookingPaymentAttempts.FirstOrDefaultAsync(item =>
            item.TenantId == paymentEvent.TenantId
            && item.ProviderPaymentIntentId == paymentEvent.ProviderPaymentIntentId, ct);
        if (attempt is null)
            return new(false, "No matching booking payment attempt.");
        if (attempt.Status is not (BookingPaymentAttemptStatus.Pending or BookingPaymentAttemptStatus.Expired
            or BookingPaymentAttemptStatus.Failed))
        {
            if (attempt.BookingType == BookingPaymentType.TableReservation
                && attempt.Status is BookingPaymentAttemptStatus.Succeeded or BookingPaymentAttemptStatus.ManualRefundDue
                && attempt.JournalEntryId is null
                && _paymentAccountingService is not null)
                await _paymentAccountingService.CreateTableReservationDepositJournalAsync(attempt.Id, ct);
            return new(true, null, attempt.ReservationId ?? attempt.HotelReservationId,
                attempt.Id, attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());
        }
        if (paymentEvent.Type == WebhookEventType.Unknown)
            return new(true, null, attempt.ReservationId ?? attempt.HotelReservationId,
                attempt.Id, attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());

        attempt.UpdatedAt = DateTimeOffset.UtcNow;
        if (paymentEvent.Type == WebhookEventType.PaymentFailed)
        {
            attempt.Status = BookingPaymentAttemptStatus.Failed;
            attempt.FailureReason = paymentEvent.FailureReason;
            await ReleaseBookingHoldAsync(attempt, ct);
            await _db.SaveChangesAsync(ct);
            return new(true, null, attempt.ReservationId ?? attempt.HotelReservationId,
                attempt.Id, attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());
        }

        var bookingIsStillHeld = attempt.BookingType switch
        {
            BookingPaymentType.TableReservation when attempt.ReservationId is Guid pendingReservationId =>
                await _db.Reservations.AnyAsync(item => item.Id == pendingReservationId
                    && item.TenantId == attempt.TenantId
                    && item.Status == ReservationStatus.PaymentPending
                    && item.PaymentHoldExpiresAt > DateTimeOffset.UtcNow, ct),
            BookingPaymentType.HotelReservation when attempt.HotelReservationId is Guid hotelReservationId =>
                await _db.HotelReservations.AnyAsync(item => item.Id == hotelReservationId
                    && item.TenantId == attempt.TenantId
                    && item.Status == "PaymentPending"
                    && item.PaymentHoldExpiresAt > DateTimeOffset.UtcNow, ct),
            _ => false
        };
        if (attempt.Status is BookingPaymentAttemptStatus.Expired or BookingPaymentAttemptStatus.Failed
            || !bookingIsStillHeld)
        {
            attempt.Status = BookingPaymentAttemptStatus.ManualRefundDue;
            attempt.RefundAmount = attempt.Amount;
            attempt.RefundFailureReason = "Payment succeeded after the booking hold was released; refund the customer manually.";
            attempt.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (attempt.BookingType == BookingPaymentType.TableReservation
                && _paymentAccountingService is not null)
                await _paymentAccountingService.CreateTableReservationDepositJournalAsync(attempt.Id, ct);
            return new(true, null, attempt.ReservationId ?? attempt.HotelReservationId,
                attempt.Id, attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());
        }

        attempt.FailureReason = null;
        if (attempt.BookingType == BookingPaymentType.TableReservation && attempt.ReservationId is Guid reservationId)
        {
            var reservation = await _db.Reservations
                .FirstOrDefaultAsync(item => item.Id == reservationId && item.TenantId == attempt.TenantId, ct);
            if (reservation is null)
                return new(false, "The paid table reservation no longer exists.", reservationId, attempt.Id);
            reservation.Status = ReservationStatus.Confirmed;
            reservation.DepositCollectedAmount += attempt.Amount;
            reservation.PaymentHoldExpiresAt = null;
        }
        else if (attempt.HotelReservationId is Guid hotelReservationId)
        {
            var folioPayment = await _hotelFolioService.CollectBookingDepositAsync(
                attempt, ct);
            if (!folioPayment.Success)
                return new(false, folioPayment.Error, hotelReservationId, attempt.Id,
                    attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());
            return new(true, null, hotelReservationId, attempt.Id,
                attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());
        }
        attempt.Status = BookingPaymentAttemptStatus.Succeeded;
        attempt.SucceededAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        var accountingError = attempt.BookingType == BookingPaymentType.TableReservation
            && _paymentAccountingService is not null
                ? (await _paymentAccountingService.CreateTableReservationDepositJournalAsync(attempt.Id, ct)).Error
                : null;
        return new(true, accountingError, attempt.ReservationId ?? attempt.HotelReservationId,
            attempt.Id, attempt.Amount, attempt.CurrencyCode,
            Status: attempt.Status.ToString());
    }

    public async Task<(bool Success, string? Error)> ProcessTableNoShowAsync(
        Guid reservationId,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var reservationExists = await _db.Reservations.AsNoTracking()
            .AnyAsync(item => item.Id == reservationId && item.TenantId == tenantId, ct);
        if (!reservationExists)
            return (false, "Reservation not found.");
        var attempts = await _db.BookingPaymentAttempts
            .Where(item => item.TenantId == tenantId && item.ReservationId == reservationId
                && item.Status == BookingPaymentAttemptStatus.Succeeded)
            .OrderBy(item => item.CreatedAt)
            .ToListAsync(ct);
        if (attempts.Count == 0)
            return (true, null);

        var warnings = new List<string>();
        if (_paymentAccountingService is null)
            warnings.Add("Finance accounting is unavailable; reservation deposit and refund journals require reconciliation.");
        foreach (var attempt in attempts)
        {
            var refundAmount = decimal.Round(Math.Max(0m, attempt.Amount - attempt.NoShowFeeAmount), 2);
            if (refundAmount <= 0m)
            {
                attempt.RefundAmount = 0m;
                attempt.Status = BookingPaymentAttemptStatus.Refunded;
                attempt.RefundedAt = DateTimeOffset.UtcNow;
                attempt.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
                var deposit = _paymentAccountingService is null
                    ? null
                    : await _paymentAccountingService.CreateTableReservationDepositJournalAsync(attempt.Id, ct);
                var retainedFeeJournal = _paymentAccountingService is null
                    ? null
                    : await _paymentAccountingService.CreateTableReservationRefundJournalAsync(
                        attempt.Id, "provider", 0m, "table_reservation_refund", ct);
                if (deposit is { Success: false })
                    warnings.Add($"Deposit {attempt.Id}: Finance journal pending: {deposit.Error}");
                if (retainedFeeJournal is { Success: false })
                    warnings.Add($"No-show fee {attempt.Id}: Finance journal pending: {retainedFeeJournal.Error}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(attempt.ProviderPaymentIntentId))
            {
                attempt.Status = BookingPaymentAttemptStatus.ManualRefundDue;
                attempt.RefundAmount = refundAmount;
                attempt.RefundFailureReason = "Provider payment reference is missing; record the refund manually.";
                attempt.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
                var deposit = _paymentAccountingService is null
                    ? null
                    : await _paymentAccountingService.CreateTableReservationDepositJournalAsync(attempt.Id, ct);
                var feeJournal = _paymentAccountingService is null
                    ? null
                    : await _paymentAccountingService.CreateTableReservationNoShowFeeJournalAsync(attempt.Id, ct);
                if (deposit is { Success: false })
                    warnings.Add($"Deposit {attempt.Id}: Finance journal pending: {deposit.Error}");
                if (feeJournal is { Success: false })
                    warnings.Add($"No-show fee {attempt.Id}: Finance journal pending: {feeJournal.Error}");
                warnings.Add($"Automatic refund of {refundAmount:0.00} {attempt.CurrencyCode} could not be attempted; record it manually because the provider payment reference is missing.");
                continue;
            }

            var gateway = await GetGatewayAsync(tenantId, attempt.Provider, ct);
            var refund = await gateway.RefundAsync(attempt.ProviderPaymentIntentId, refundAmount, ct);
            attempt.RefundAmount = refundAmount;
            attempt.UpdatedAt = DateTimeOffset.UtcNow;
            if (refund.Success)
            {
                attempt.Status = BookingPaymentAttemptStatus.Refunded;
                attempt.RefundReference = attempt.ProviderPaymentIntentId;
                attempt.RefundedAt = DateTimeOffset.UtcNow;
                attempt.RefundFailureReason = null;
            }
            else
            {
                attempt.Status = BookingPaymentAttemptStatus.ManualRefundDue;
                attempt.RefundFailureReason = refund.Error ?? "Provider did not confirm the refund.";
            }
            await _db.SaveChangesAsync(ct);

            var depositJournal = _paymentAccountingService is null
                ? null
                : await _paymentAccountingService.CreateTableReservationDepositJournalAsync(attempt.Id, ct);
            var accounting = _paymentAccountingService is null
                ? null
                : refund.Success
                    ? await _paymentAccountingService.CreateTableReservationRefundJournalAsync(
                        attempt.Id, "provider", refundAmount, "table_reservation_refund", ct)
                    : await _paymentAccountingService.CreateTableReservationNoShowFeeJournalAsync(attempt.Id, ct);
            if (depositJournal is { Success: false })
                warnings.Add($"Deposit {attempt.Id}: Finance journal pending: {depositJournal.Error}");
            if (accounting is { Success: false })
                warnings.Add($"Refund or no-show fee {attempt.Id}: Finance journal pending: {accounting.Error}");
            if (!refund.Success)
                warnings.Add($"Automatic refund of {refundAmount:0.00} {attempt.CurrencyCode} failed; record a manual refund: {attempt.RefundFailureReason}");
        }
        return (true, warnings.Count == 0 ? null : string.Join(" ", warnings));
    }

    public async Task<string?> MarkTableReservationCancelledForManualRefundAsync(
        Guid reservationId,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var attempts = await _db.BookingPaymentAttempts
            .Where(item => item.TenantId == tenantId && item.ReservationId == reservationId
                && item.Status == BookingPaymentAttemptStatus.Succeeded)
            .ToListAsync(ct);
        if (attempts.Count == 0)
            return null;

        foreach (var attempt in attempts)
        {
            attempt.Status = BookingPaymentAttemptStatus.ManualRefundDue;
            attempt.RefundAmount = attempt.Amount;
            attempt.RefundFailureReason = "Reservation cancelled; record the customer refund manually.";
            attempt.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
        return "Reservation cancelled. Record the full deposit refund for each successful payment attempt.";
    }

    public async Task<string?> SettleCompletedTableReservationAsync(
        Guid reservationId,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var attempts = await _db.BookingPaymentAttempts.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.ReservationId == reservationId
                && item.Status == BookingPaymentAttemptStatus.Succeeded)
            .OrderBy(item => item.CreatedAt)
            .Select(item => item.Id)
            .ToListAsync(ct);
        var errors = new List<string>();
        foreach (var attemptId in attempts)
        {
            if (_paymentAccountingService is null)
                return "Reservation completed, but the deposit Finance settlement is pending reconciliation.";
            var result = await _paymentAccountingService.CreateTableReservationCompletionJournalAsync(attemptId, ct);
            if (!result.Success)
                errors.Add(result.Error ?? $"Could not settle deposit {attemptId}.");
        }
        return errors.Count == 0
            ? null
            : $"Reservation completed, but deposit Finance settlement is pending: {string.Join(" ", errors)}";
    }

    public async Task<(bool Success, string? Error)> RecordManualBookingRefundAsync(
        Guid attemptId,
        string refundMethod,
        string reference,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var attempt = await _db.BookingPaymentAttempts.FirstOrDefaultAsync(item =>
            item.Id == attemptId && item.TenantId == tenantId, ct);
        if (attempt is null)
            return (false, "Booking payment attempt not found.");
        if (attempt.Status != BookingPaymentAttemptStatus.ManualRefundDue)
            return (false, $"A manual refund cannot be recorded for an attempt in status {attempt.Status}.");
        if (refundMethod is not ("cash" or "bank" or "bank_transfer"))
            return (false, "Refund method must be cash or bank transfer.");
        if (string.IsNullOrWhiteSpace(reference) || reference.Trim().Length > 120)
            return (false, "Enter a refund reference of 1 to 120 characters.");
        if (attempt.RefundAmount <= 0)
            return (false, "This booking has no outstanding refund amount.");
        if (_paymentAccountingService is null)
            return (false, "Finance accounting is unavailable; the manual refund was not recorded.");

        var deposit = await _paymentAccountingService.CreateTableReservationDepositJournalAsync(attempt.Id, ct);
        if (!deposit.Success)
            return (false, $"Reservation deposit Finance journal is pending: {deposit.Error}");
        var journal = await _paymentAccountingService.CreateTableReservationRefundJournalAsync(
            attempt.Id, refundMethod.Trim().ToLowerInvariant(), attempt.RefundAmount, "table_reservation_manual_refund", ct);
        if (!journal.Success)
            return (false, journal.Error);

        attempt.Status = BookingPaymentAttemptStatus.Refunded;
        attempt.RefundReference = reference.Trim();
        attempt.RefundedAt = DateTimeOffset.UtcNow;
        attempt.RefundFailureReason = null;
        attempt.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<BookingPaymentStartResult> RefreshPaymentAttemptStatusAsync(
        Guid attemptId,
        CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var attempt = await _db.BookingPaymentAttempts
            .FirstOrDefaultAsync(item => item.Id == attemptId && item.TenantId == tenantId, ct);
        if (attempt is null)
            return new(false, "Booking payment attempt not found.");
        if (attempt.Status != BookingPaymentAttemptStatus.Pending)
            return new(true, null, attempt.ReservationId ?? attempt.HotelReservationId,
                attempt.Id, attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());

        if (!string.IsNullOrWhiteSpace(attempt.ProviderPaymentIntentId))
        {
            var gateway = await GetGatewayAsync(tenantId, attempt.Provider, ct);
            var providerStatus = await gateway.CheckTransactionStatusAsync(attempt.ProviderPaymentIntentId, ct);
            if (providerStatus is not null && providerStatus.Status != PaymentCheckStatus.Pending)
                return await HandlePaymentEventAsync(new PaymentWebhookEvent(
                    providerStatus.Status == PaymentCheckStatus.Succeeded
                        ? WebhookEventType.PaymentSucceeded
                        : WebhookEventType.PaymentFailed,
                    attempt.ProviderPaymentIntentId,
                    tenantId,
                    attempt.Id,
                    providerStatus.FailureReason,
                    providerStatus.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed"), ct);
        }

        if (attempt.HoldExpiresAt <= DateTimeOffset.UtcNow)
        {
            attempt.Status = BookingPaymentAttemptStatus.Expired;
            attempt.FailureReason = "Booking payment hold expired before the provider confirmed payment.";
            attempt.UpdatedAt = DateTimeOffset.UtcNow;
            await ReleaseBookingHoldAsync(attempt, ct);
            await _db.SaveChangesAsync(ct);
        }
        return new(true, null, attempt.ReservationId ?? attempt.HotelReservationId,
            attempt.Id, attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());
    }

    private async Task<BookingPaymentStartResult> InitiateCollectionAsync(
        BookingPaymentAttempt attempt,
        BookingCollectionDetails details,
        Venue? venue,
        Tenant? tenant,
        CancellationToken ct)
    {
        var channel = details.Channel.Trim().ToLowerInvariant();
        if (channel is not ("mobile_money" or "card"))
            return await FailInitiationAsync(attempt, "Payment channel must be mobile_money or card.", ct);
        var gateway = await _gatewayFactory.GetGatewayAsync(attempt.TenantId, ct);
        var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
        var selectedPartner = partners.FirstOrDefault(item =>
            string.Equals(item.Code, details.PartnerCode, StringComparison.OrdinalIgnoreCase));
        var hostedCardCheckout = channel == "card" && gateway is PaystackPaymentGateway
            && string.IsNullOrWhiteSpace(details.PartnerCode);
        if (!hostedCardCheckout)
        {
            var expectedType = channel == "card" ? "card" : "momo";
            if (selectedPartner is null || !string.Equals(selectedPartner.AccountType, expectedType, StringComparison.OrdinalIgnoreCase))
                return await FailInitiationAsync(attempt, "Choose an active provider matching the selected payment method.", ct);
            if (string.IsNullOrWhiteSpace(details.AccountNumber))
                return await FailInitiationAsync(attempt, "Enter the customer's payment account number.", ct);
        }
        else if (string.IsNullOrWhiteSpace(details.Email))
        {
            return await FailInitiationAsync(attempt, "Enter the customer's email for secure card checkout.", ct);
        }

        var collection = new PaymentCollectionDetails(
            details.PartnerCode ?? string.Empty,
            details.AccountNumber ?? string.Empty,
            details.AccountName,
            details.Email,
            details.Narration,
            details.ExpiryDateMonth,
            details.ExpiryDateYear,
            details.Cvv,
            attempt.Id.ToString("N"),
            channel);
        if (gateway is EganowPaymentGateway)
        {
            if (venue is null || tenant is null)
                return await FailInitiationAsync(attempt, "Tenant and venue details are required for this payment.", ct);
            var transactionId = EganowTransactionIdGenerator.ForTenant(
                tenant.Name, venue.Name, EganowTransactionDirection.Collection, DateTimeOffset.UtcNow);
            collection = collection with { TransactionId = transactionId };
        }

        var result = await gateway.CreatePaymentIntentAsync(
            attempt.Amount,
            attempt.CurrencyCode,
            attempt.TenantId,
            attempt.Id,
            collection,
            ct);
        if (!result.Success || string.IsNullOrWhiteSpace(result.ProviderPaymentIntentId))
            return await FailInitiationAsync(attempt,
                result.Error ?? "Payment provider did not return a transaction reference.", ct);

        attempt.Provider = gateway.GetType().Name.Replace("PaymentGateway", string.Empty).ToLowerInvariant();
        attempt.ProviderPaymentIntentId = result.ProviderPaymentIntentId;
        attempt.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        if (string.Equals(result.Status, "successful", StringComparison.OrdinalIgnoreCase))
            await HandlePaymentEventAsync(new PaymentWebhookEvent(
                WebhookEventType.PaymentSucceeded,
                result.ProviderPaymentIntentId,
                attempt.TenantId,
                attempt.Id,
                null,
                result.Status), ct);

        return new(true, null, attempt.ReservationId ?? attempt.HotelReservationId, attempt.Id,
            attempt.Amount, attempt.CurrencyCode, result.ClientSecret, result.RedirectHtml, result.Status ?? "pending");
    }

    private async Task<BookingPaymentStartResult> FailInitiationAsync(
        BookingPaymentAttempt attempt,
        string error,
        CancellationToken ct)
    {
        attempt.Status = BookingPaymentAttemptStatus.Failed;
        attempt.FailureReason = error;
        attempt.UpdatedAt = DateTimeOffset.UtcNow;
        await ReleaseBookingHoldAsync(attempt, ct);
        await _db.SaveChangesAsync(ct);
        return new(false, error, attempt.ReservationId ?? attempt.HotelReservationId,
            attempt.Id, attempt.Amount, attempt.CurrencyCode, Status: attempt.Status.ToString());
    }

    private async Task ReleaseBookingHoldAsync(BookingPaymentAttempt attempt, CancellationToken ct)
    {
        if (attempt.ReservationId is Guid reservationId)
        {
            var reservation = await _db.Reservations
                .FirstOrDefaultAsync(item => item.Id == reservationId && item.TenantId == attempt.TenantId, ct);
            if (reservation is not null && reservation.Status == ReservationStatus.PaymentPending)
            {
                reservation.Status = ReservationStatus.Cancelled;
                reservation.CancelledAt = DateTimeOffset.UtcNow;
                reservation.PaymentHoldExpiresAt = null;
            }
        }
        if (attempt.HotelReservationId is Guid hotelReservationId)
        {
            var reservation = await _db.HotelReservations
                .FirstOrDefaultAsync(item => item.Id == hotelReservationId && item.TenantId == attempt.TenantId, ct);
            if (reservation is not null && reservation.Status == "PaymentPending")
            {
                reservation.Status = "Cancelled";
                reservation.CancelledAt = DateTimeOffset.UtcNow;
                reservation.PaymentHoldExpiresAt = null;
                reservation.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
    }

    private async Task<TenantBookingPaymentSettings> LoadSettingsAsync(Guid tenantId, CancellationToken ct) =>
        await _db.TenantBookingPaymentSettings.FirstOrDefaultAsync(item => item.TenantId == tenantId, ct)
        ?? new TenantBookingPaymentSettings { TenantId = tenantId };

    private async Task<IPaymentGateway> GetGatewayAsync(Guid tenantId, string provider, CancellationToken ct) =>
        Enum.TryParse<PaymentGatewayProvider>(provider, true, out var paymentProvider)
            ? await _gatewayFactory.GetPluggableGatewayAsync(tenantId, paymentProvider, ct)
                ?? new UnconfiguredPaymentGateway()
            : await _gatewayFactory.GetGatewayAsync(tenantId, ct);

    private static decimal CalculateAmount(string calculationType, decimal value, decimal basis) =>
        decimal.Round(calculationType == "Percentage" ? basis * value / 100m : value, 2);

    private static decimal CalculateAttemptNoShowFee(Reservation reservation, decimal attemptAmount)
    {
        if (reservation.DepositRequiredAmount <= 0 || attemptAmount >= reservation.DepositRequiredAmount)
            return Math.Min(reservation.NoShowFeeAmount, attemptAmount);
        return Math.Min(
            reservation.NoShowFeeAmount,
            decimal.Round(reservation.NoShowFeeAmount * attemptAmount / reservation.DepositRequiredAmount, 2));
    }

    private static string? NormalizeCalculationType(string value) =>
        value.Equals("Fixed", StringComparison.OrdinalIgnoreCase) ? "Fixed"
            : value.Equals("Percentage", StringComparison.OrdinalIgnoreCase) ? "Percentage"
            : null;
    private static bool IsMobileMoney(string channel) => channel.Equals("mobile_money", StringComparison.OrdinalIgnoreCase);
    private Guid RequireTenantId() =>
        _tenantContext.TenantId ?? throw new InvalidOperationException("No tenant resolved for this request.");

    private static BookingPaymentSettingsDto ToDto(TenantBookingPaymentSettings settings) =>
        new(settings.TableDepositEnabled, settings.TableDepositCalculationType, settings.TableDepositValue,
            settings.TableNoShowFeeCalculationType, settings.TableNoShowFeeValue, settings.PaymentHoldMinutes);
}

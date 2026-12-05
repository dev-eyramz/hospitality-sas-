using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Hotel;

public sealed record CollectHotelDepositRequest(
    Guid ReservationId,
    Guid IdempotencyKey,
    decimal Amount,
    Guid AssetAccountId,
    Guid DepositLiabilityChargeCodeId,
    string PaymentMethod);

public sealed record CollectHotelFolioPaymentRequest(
    Guid FolioId,
    Guid FolioWindowId,
    Guid IdempotencyKey,
    decimal Amount,
    Guid AssetAccountId,
    string PaymentMethod);

public sealed record PostHotelFolioChargeRequest(
    Guid FolioId,
    Guid FolioWindowId,
    Guid ChargeCodeId,
    Guid IdempotencyKey,
    string Description,
    decimal Amount,
    DateOnly BusinessDate,
    string? AdjustmentReason = null);

public sealed record CreateHotelFolioWindowRequest(Guid FolioId, string Name);
public sealed record TransferHotelFolioChargeRequest(
    Guid ChargeId,
    Guid ToWindowId,
    Guid IdempotencyKey,
    string Reason);

public sealed record HotelFolioOperationResult(
    bool Success,
    string? Error,
    Guid? Id = null,
    bool AlreadyApplied = false,
    bool NotFound = false,
    bool Invalid = false);

public sealed partial class HotelFolioService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly HotelLedgerService _ledger;
    private readonly FinanceService _financeService;

    public HotelFolioService(
        AppDbContext db,
        ITenantContext tenantContext,
        HotelLedgerService ledger,
        FinanceService financeService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _ledger = ledger;
        _financeService = financeService;
    }

    public async Task<HotelFolioOperationResult> CreateWindowAsync(
        CreateHotelFolioWindowRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120)
            return Invalid("Folio window name must be between 1 and 120 characters.");
        var folio = await _db.GuestFolios.FirstOrDefaultAsync(item => item.Id == request.FolioId, ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        if (folio.Status != "Open")
            return Conflict("Windows can only be added to an open folio.");
        var nextNumber = await _db.HotelFolioWindows
            .Where(window => window.FolioId == folio.Id)
            .Select(window => (int?)window.WindowNumber)
            .MaxAsync(ct) ?? 0;
        var window = new HotelFolioWindow
        {
            Id = Guid.NewGuid(),
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            WindowNumber = nextNumber + 1,
            Name = request.Name.Trim(),
            Status = "Open"
        };
        _db.HotelFolioWindows.Add(window);
        await _db.SaveChangesAsync(ct);
        return Success(window.Id);
    }

    public async Task<HotelFolioOperationResult> CollectDepositAsync(
        CollectHotelDepositRequest request,
        CancellationToken ct)
        => await CollectDepositCoreAsync(request, allowPaymentPending: false, bookingAttempt: null, ct: ct);

    public async Task<HotelFolioOperationResult> CollectBookingDepositAsync(
        BookingPaymentAttempt attempt,
        CancellationToken ct)
    {
        if (attempt.BookingType != BookingPaymentType.HotelReservation
            || attempt.HotelReservationId is not Guid reservationId)
            return Invalid("A hotel reservation payment attempt is required.");
        var mapping = await _db.HotelDepositAccountingMappings.AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == attempt.TenantId && item.VenueId == attempt.VenueId, ct);
        if (mapping is null)
            return Conflict("Hotel deposit accounting is not configured for this venue.");

        return await CollectDepositCoreAsync(
            new CollectHotelDepositRequest(
                reservationId,
                attempt.Id,
                attempt.Amount,
                mapping.AssetAccountId,
                mapping.DepositLiabilityChargeCodeId,
                attempt.Channel == "card" ? "Card" : "MobileMoney"),
            allowPaymentPending: true,
            bookingAttempt: attempt,
            ct: ct);
    }

    private async Task<HotelFolioOperationResult> CollectDepositCoreAsync(
        CollectHotelDepositRequest request,
        bool allowPaymentPending,
        BookingPaymentAttempt? bookingAttempt,
        CancellationToken ct)
    {
        if (!ValidIdempotencyKey(request.IdempotencyKey) ||
            request.Amount <= 0 ||
            decimal.Round(request.Amount, 4) != request.Amount ||
            string.IsNullOrWhiteSpace(request.PaymentMethod) ||
            request.PaymentMethod.Trim().Length > 40)
            return Invalid("Deposit amount, payment method, or idempotency key is invalid.");

        var hash = Hash(new
        {
            request.ReservationId,
            request.Amount,
            request.AssetAccountId,
            request.DepositLiabilityChargeCodeId,
            PaymentMethod = request.PaymentMethod.Trim()
        });
        var prior = await _db.FolioPayments.AsNoTracking()
            .FirstOrDefaultAsync(payment => payment.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
        {
            if (prior.RequestHash != hash)
                return Conflict("This payment idempotency key was already used with different details.");
            if (bookingAttempt is null)
                return Success(prior.Id, alreadyApplied: true);

            await using var retryTransaction = await _db.Database.BeginTransactionAsync(ct);
            var retryReservation = await _db.HotelReservations
                .FromSqlInterpolated($"SELECT * FROM hotel_reservations WHERE id = {request.ReservationId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (retryReservation is null)
                return NotFound("Reservation not found.");
            CompleteProviderBookingDeposit(bookingAttempt, retryReservation);
            await _db.SaveChangesAsync(ct);
            await retryTransaction.CommitAsync(ct);
            return Success(prior.Id, alreadyApplied: true);
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reservation = await _db.HotelReservations
            .FromSqlInterpolated($"SELECT * FROM hotel_reservations WHERE id = {request.ReservationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reservation is null)
            return NotFound("Reservation not found.");
        if (bookingAttempt is not null &&
            (bookingAttempt.TenantId != reservation.TenantId
             || bookingAttempt.VenueId != reservation.VenueId
             || bookingAttempt.HotelReservationId != reservation.Id
             || bookingAttempt.Amount != request.Amount
             || bookingAttempt.Id != request.IdempotencyKey))
            return Conflict("Booking payment attempt does not match the reservation deposit.");
        var statusAllowsDeposit = reservation.Status is "Reserved" or "CheckedIn";
        var heldProviderPayment = allowPaymentPending
            && reservation.Status == "PaymentPending"
            && reservation.PaymentHoldExpiresAt > DateTimeOffset.UtcNow;
        if (!statusAllowsDeposit && !heldProviderPayment)
            return Conflict("Deposits can only be collected for reserved or checked-in stays.");
        var priorAfterLock = await _db.FolioPayments.AsNoTracking()
            .FirstOrDefaultAsync(payment => payment.IdempotencyKey == request.IdempotencyKey, ct);
        if (priorAfterLock is not null)
        {
            if (priorAfterLock.RequestHash != hash)
                return Conflict("This payment idempotency key was already used with different details.");
            if (bookingAttempt is not null)
                CompleteProviderBookingDeposit(bookingAttempt, reservation);
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(priorAfterLock.Id, alreadyApplied: true);
        }
        if (request.Amount > reservation.DepositRequiredAmount - reservation.DepositCollectedAmount)
            return Conflict("Deposit collection exceeds the remaining amount required by this reservation.");

        var folio = await _db.GuestFolios
            .FirstOrDefaultAsync(item => item.ReservationId == reservation.Id && item.Status == "Open", ct);
        if (folio is null)
            return Conflict("An open folio is required to collect a reservation deposit.");
        var window = await PrimaryWindowAsync(folio.Id, ct);
        if (window is null)
            return Conflict("The reservation folio has no open primary window.");
        var accounts = await ResolvePaymentAccountsAsync(
            request.AssetAccountId, request.DepositLiabilityChargeCodeId, reservation.VenueId, ct);
        if (accounts.Error is not null)
            return Conflict(accounts.Error);
        var (businessDate, dateError) = await VenueLocalDateAsync(reservation.VenueId, ct);
        if (dateError is not null || businessDate is null)
            return Conflict(dateError ?? "Venue-local date could not be determined.");

        var journal = await _ledger.PostJournalAsync(
            reservation.VenueId,
            businessDate.Value,
            request.IdempotencyKey,
            "hotel_deposit",
            reservation.Id,
            "Reservation advance deposit",
            [
                new JournalLineRequest(accounts.Asset!.Id, request.Amount, 0m, "Deposit received"),
                new JournalLineRequest(accounts.Liability!.Id, 0m, request.Amount, "Guest deposit liability")
            ],
            ct);
        if (!journal.Success || journal.Id is null)
            return Conflict(journal.Error ?? "Deposit Finance journal could not be posted.");

        var payment = new FolioPayment
        {
            Id = Guid.NewGuid(),
            TenantId = reservation.TenantId,
            FolioId = folio.Id,
            FolioWindowId = window.Id,
            Amount = request.Amount,
            CurrencyCode = folio.CurrencyCode,
            PaymentMethod = request.PaymentMethod.Trim(),
            Status = "Posted",
            JournalEntryId = journal.Id.Value,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            IsDeposit = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.FolioPayments.Add(payment);
        reservation.DepositCollectedAmount += request.Amount;
        reservation.Balance -= request.Amount;
        folio.Balance -= request.Amount;
        if (bookingAttempt is not null)
            CompleteProviderBookingDeposit(bookingAttempt, reservation);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(payment.Id);
    }

    private static void CompleteProviderBookingDeposit(
        BookingPaymentAttempt attempt,
        HotelReservation reservation)
    {
        reservation.Status = "Reserved";
        reservation.PaymentHoldExpiresAt = null;
        reservation.UpdatedAt = DateTimeOffset.UtcNow;
        attempt.Status = BookingPaymentAttemptStatus.Succeeded;
        attempt.SucceededAt ??= DateTimeOffset.UtcNow;
        attempt.FailureReason = null;
        attempt.UpdatedAt = DateTimeOffset.UtcNow;
    }

    public async Task<HotelFolioOperationResult> PostChargeAsync(
        PostHotelFolioChargeRequest request,
        CancellationToken ct)
    {
        if (!ValidIdempotencyKey(request.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(request.Description) ||
            request.Description.Trim().Length > 250 ||
            request.Amount <= 0 || decimal.Round(request.Amount, 4) != request.Amount ||
            request.AdjustmentReason?.Trim().Length > 500)
            return Invalid("Charge amount, description, adjustment reason, or idempotency key is invalid.");
        var duplicate = await _db.FolioCharges.AsNoTracking()
            .FirstOrDefaultAsync(charge => charge.IdempotencyKey == request.IdempotencyKey, ct);
        if (duplicate is not null)
            return duplicate.FolioId == request.FolioId &&
                   duplicate.FolioWindowId == request.FolioWindowId &&
                   duplicate.ChargeCodeId == request.ChargeCodeId &&
                   duplicate.Description == request.Description.Trim() &&
                   duplicate.Amount == request.Amount &&
                   duplicate.BusinessDate == request.BusinessDate &&
                   duplicate.AdjustmentReason == request.AdjustmentReason?.Trim()
                ? Success(duplicate.Id, alreadyApplied: true)
                : Conflict("This charge idempotency key was already used with different details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var folio = await _db.GuestFolios
            .FromSqlInterpolated($"SELECT * FROM guest_folios WHERE id = {request.FolioId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        if (folio.Status != "Open")
            return Conflict("Charges can only be posted to an open folio.");
        var window = await _db.HotelFolioWindows
            .FirstOrDefaultAsync(item => item.Id == request.FolioWindowId &&
                item.FolioId == folio.Id && item.Status == "Open", ct);
        if (window is null)
            return Conflict("Select an open window on this folio.");
        var reservation = await _db.HotelReservations
            .FirstOrDefaultAsync(item => item.Id == folio.ReservationId, ct);
        if (reservation is null)
            return Conflict("The folio reservation is missing.");
        var chargeCode = await _db.HotelChargeCodes.AsNoTracking()
            .FirstOrDefaultAsync(code => code.Id == request.ChargeCodeId &&
                code.VenueId == reservation.VenueId && code.IsActive &&
                code.Category != HotelChargeCategory.DepositLiability &&
                code.Category != HotelChargeCategory.Tax, ct);
        if (chargeCode is null)
            return Conflict("Select an active revenue charge code for this venue.");
        if (request.AdjustmentReason is not null && chargeCode.RequiresApprovalForAdjustment)
            return Conflict("This charge code requires a separately approved adjustment workflow.");
        var receivable = await HotelReceivableAsync(reservation.VenueId, ct);
        if (receivable is null)
            return Conflict("Configure an active debit-normal Asset account with code HOTEL-AR.");
        var journal = await _ledger.PostJournalAsync(
            reservation.VenueId,
            request.BusinessDate,
            request.IdempotencyKey,
            request.AdjustmentReason is null ? "hotel_folio_charge" : "hotel_folio_adjustment",
            folio.Id,
            request.Description.Trim(),
            [
                new JournalLineRequest(receivable.Id, request.Amount, 0m, "Hotel guest receivable"),
                new JournalLineRequest(chargeCode.GlAccountId, 0m, request.Amount, request.Description.Trim())
            ],
            ct);
        if (!journal.Success || journal.Id is null)
            return Conflict(journal.Error ?? "Folio charge could not be posted to Finance.");

        var charge = new FolioCharge
        {
            Id = Guid.NewGuid(),
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            FolioWindowId = window.Id,
            ChargeCodeId = chargeCode.Id,
            JournalEntryId = journal.Id.Value,
            IdempotencyKey = request.IdempotencyKey,
            BusinessDate = request.BusinessDate,
            Description = request.Description.Trim(),
            ChargeType = chargeCode.Category.ToString(),
            Amount = request.Amount,
            AdjustmentReason = request.AdjustmentReason?.Trim(),
            PostedAt = DateTimeOffset.UtcNow
        };
        _db.FolioCharges.Add(charge);
        folio.Balance += request.Amount;
        reservation.Balance += request.Amount;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(charge.Id);
    }

    public async Task<HotelFolioOperationResult> CollectPaymentAsync(
        CollectHotelFolioPaymentRequest request,
        CancellationToken ct)
    {
        if (!ValidIdempotencyKey(request.IdempotencyKey) ||
            request.Amount <= 0 || decimal.Round(request.Amount, 4) != request.Amount ||
            string.IsNullOrWhiteSpace(request.PaymentMethod) || request.PaymentMethod.Trim().Length > 40)
            return Invalid("Payment amount, payment method, or idempotency key is invalid.");
        var hash = Hash(new
        {
            request.FolioId,
            request.FolioWindowId,
            request.Amount,
            request.AssetAccountId,
            PaymentMethod = request.PaymentMethod.Trim()
        });
        var prior = await _db.FolioPayments.AsNoTracking()
            .FirstOrDefaultAsync(payment => payment.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
            return prior.RequestHash == hash
                ? Success(prior.Id, alreadyApplied: true)
                : Conflict("This payment idempotency key was already used with different details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var folio = await _db.GuestFolios
            .FromSqlInterpolated($"SELECT * FROM guest_folios WHERE id = {request.FolioId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        if (folio.Status != "Open" || request.Amount > folio.Balance)
            return Conflict("Payment must not exceed the positive balance on an open folio.");
        var window = await _db.HotelFolioWindows
            .FirstOrDefaultAsync(item => item.Id == request.FolioWindowId &&
                item.FolioId == folio.Id && item.Status == "Open", ct);
        if (window is null)
            return Conflict("Select an open window on this folio.");
        var reservation = await _db.HotelReservations
            .FirstOrDefaultAsync(item => item.Id == folio.ReservationId, ct);
        if (reservation is null)
            return Conflict("The folio reservation is missing.");
        var asset = await _db.ChartOfAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == request.AssetAccountId &&
                account.IsActive && account.AccountType == "Asset" &&
                account.NormalBalance == "Debit" &&
                (account.VenueId == null || account.VenueId == reservation.VenueId), ct);
        var receivable = await HotelReceivableAsync(reservation.VenueId, ct);
        if (asset is null || receivable is null)
            return Conflict("Select an active debit-normal Asset payment account and configure the HOTEL-AR account.");
        var (businessDate, dateError) = await VenueLocalDateAsync(reservation.VenueId, ct);
        if (dateError is not null || businessDate is null)
            return Conflict(dateError ?? "Venue-local date could not be determined.");
        var journal = await _ledger.PostJournalAsync(
            reservation.VenueId,
            businessDate.Value,
            request.IdempotencyKey,
            "hotel_folio_payment",
            folio.Id,
            "Hotel folio payment",
            [
                new JournalLineRequest(asset.Id, request.Amount, 0m, "Guest payment received"),
                new JournalLineRequest(receivable.Id, 0m, request.Amount, "Hotel guest receivable settled")
            ],
            ct);
        if (!journal.Success || journal.Id is null)
            return Conflict(journal.Error ?? "Folio payment could not be posted to Finance.");

        var payment = new FolioPayment
        {
            Id = Guid.NewGuid(),
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            FolioWindowId = window.Id,
            Amount = request.Amount,
            CurrencyCode = folio.CurrencyCode,
            PaymentMethod = request.PaymentMethod.Trim(),
            Status = "Posted",
            JournalEntryId = journal.Id.Value,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.FolioPayments.Add(payment);
        folio.Balance -= request.Amount;
        reservation.Balance -= request.Amount;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(payment.Id);
    }

    public async Task<HotelFolioOperationResult> TransferChargeAsync(
        TransferHotelFolioChargeRequest request,
        CancellationToken ct)
    {
        if (!ValidIdempotencyKey(request.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500)
            return Invalid("Transfer reason and idempotency key are required.");
        var hash = Hash(request);
        var prior = await _db.Set<HotelFolioTransfer>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
            return prior.RequestHash == hash
                ? Success(prior.Id, alreadyApplied: true)
                : Conflict("This transfer idempotency key was already used with different details.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var charge = await _db.FolioCharges
            .FromSqlInterpolated($"SELECT * FROM folio_charges WHERE id = {request.ChargeId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (charge is null)
            return NotFound("Folio charge not found.");
        if (charge.VoidedAt is not null || charge.JournalEntryId is null)
            return Conflict("Only a posted, non-voided folio charge can be transferred.");
        var target = await _db.HotelFolioWindows
            .FirstOrDefaultAsync(window => window.Id == request.ToWindowId &&
                window.FolioId == charge.FolioId && window.Status == "Open", ct);
        if (target is null)
            return Conflict("The destination must be an open window on the same folio.");
        if (target.Id == charge.FolioWindowId)
            return Conflict("The charge is already assigned to that folio window.");
        var transfer = new HotelFolioTransfer
        {
            Id = Guid.NewGuid(),
            TenantId = charge.TenantId,
            FolioId = charge.FolioId,
            ChargeId = charge.Id,
            FromWindowId = charge.FolioWindowId,
            ToWindowId = target.Id,
            Reason = request.Reason.Trim(),
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            TransferredAt = DateTimeOffset.UtcNow
        };
        charge.FolioWindowId = target.Id;
        _db.Add(transfer);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(transfer.Id);
    }

    public async Task<IReadOnlyList<object>> ListWindowsAsync(Guid folioId, CancellationToken ct) =>
        await _db.HotelFolioWindows.AsNoTracking()
            .Where(window => window.FolioId == folioId)
            .OrderBy(window => window.WindowNumber)
            .Select(window => (object)new
            {
                window.Id,
                window.FolioId,
                window.WindowNumber,
                window.Name,
                window.Status,
                Balance = _db.FolioCharges.Where(charge => charge.FolioWindowId == window.Id && charge.VoidedAt == null)
                    .Sum(charge => (decimal?)charge.Amount) -
                    _db.FolioPayments.Where(payment => payment.FolioWindowId == window.Id &&
                        (payment.Status == "Posted" || payment.Status == "Refunded"))
                        .Sum(payment => (decimal?)payment.Amount -
                            _db.HotelFolioRefunds.Where(refund => refund.PaymentId == payment.Id)
                                .Sum(refund => (decimal?)refund.Amount))
            })
            .ToListAsync(ct);

    private async Task<HotelFolioWindow?> PrimaryWindowAsync(Guid folioId, CancellationToken ct) =>
        await _db.HotelFolioWindows.FirstOrDefaultAsync(window =>
            window.FolioId == folioId && window.WindowNumber == 1 && window.Status == "Open", ct);

    private async Task<ChartOfAccount?> HotelReceivableAsync(Guid venueId, CancellationToken ct) =>
        await _db.ChartOfAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Code == "HOTEL-AR" &&
                (account.VenueId == null || account.VenueId == venueId) &&
                account.IsActive && account.AccountType == "Asset" &&
                account.NormalBalance == "Debit", ct);

    private async Task<(ChartOfAccount? Asset, ChartOfAccount? Liability, string? Error)> ResolvePaymentAccountsAsync(
        Guid assetAccountId,
        Guid liabilityCodeId,
        Guid venueId,
        CancellationToken ct)
    {
        var asset = await _db.ChartOfAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == assetAccountId &&
                account.IsActive && account.AccountType == "Asset" &&
                account.NormalBalance == "Debit" &&
                (account.VenueId == null || account.VenueId == venueId), ct);
        if (asset is null)
            return (null, null, "Select an active debit-normal Asset account for the deposit receipt.");
        var liabilityCode = await _db.HotelChargeCodes.AsNoTracking()
            .FirstOrDefaultAsync(code => code.Id == liabilityCodeId &&
                code.VenueId == venueId && code.IsActive &&
                code.Category == HotelChargeCategory.DepositLiability, ct);
        if (liabilityCode is null)
            return (null, null, "Select an active DepositLiability charge code for this venue.");
        var liability = await _db.ChartOfAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == liabilityCode.GlAccountId &&
                account.IsActive && account.AccountType == "Liability" &&
                account.NormalBalance == "Credit", ct);
        return liability is null
            ? (null, null, "The selected deposit charge code must map to an active credit-normal Liability account.")
            : (asset, liability, null);
    }

    private async Task<(DateOnly? Date, string? Error)> VenueLocalDateAsync(Guid venueId, CancellationToken ct)
    {
        var (zone, timeZoneError) = await HotelVenueTimeZoneResolver.ResolveAsync(_db, venueId, ct);
        if (timeZoneError is not null || zone is null)
            return (null, timeZoneError ?? "Venue time zone could not be determined.");
        return (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime), null);
    }

    private static bool ValidIdempotencyKey(Guid key) => key != Guid.Empty;
    private static string Hash<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    private static HotelFolioOperationResult Success(Guid id, bool alreadyApplied = false) =>
        new(true, null, id, alreadyApplied);
    private static HotelFolioOperationResult Invalid(string error) => new(false, error, Invalid: true);
    private static HotelFolioOperationResult NotFound(string error) => new(false, error, NotFound: true);
    private static HotelFolioOperationResult Conflict(string error) => new(false, error);
}

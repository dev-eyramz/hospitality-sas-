using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Hotel;

public sealed record ApplyHotelDepositRequest(
    Guid FolioId,
    Guid PaymentId,
    Guid IdempotencyKey,
    decimal Amount);

public sealed record RefundHotelFolioPaymentRequest(
    Guid PaymentId,
    Guid IdempotencyKey,
    decimal Amount,
    Guid AssetAccountId,
    string Reason);

public sealed record RequestHotelFolioAdjustmentRequest(
    Guid FolioId,
    string ActionType,
    Guid? FolioWindowId,
    Guid? ChargeCodeId,
    Guid? ChargeId,
    Guid IdempotencyKey,
    decimal Amount,
    string Description,
    string Reason,
    Guid RequestedByUserId);

public sealed record DecideHotelFolioAdjustmentRequest(
    Guid AdjustmentRequestId,
    bool Approve,
    string? DecisionReason,
    Guid DecidedByUserId);

public sealed record SettleHotelFolioToCityLedgerRequest(
    Guid FolioId,
    Guid IdempotencyKey,
    DateOnly? DueDate,
    Guid SettledByUserId);

public sealed record CloseHotelFolioRequest(
    Guid FolioId,
    Guid IdempotencyKey,
    Guid ClosedByUserId);

public sealed partial class HotelFolioService
{
    public async Task<HotelFolioOperationResult> ApplyDepositAsync(
        ApplyHotelDepositRequest request,
        CancellationToken ct)
    {
        if (!ValidMovement(request.IdempotencyKey, request.Amount))
            return Invalid("Deposit application amount or idempotency key is invalid.");
        var hash = Hash(request);
        var prior = await _db.HotelFolioDepositApplications.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
            return prior.RequestHash == hash
                ? Success(prior.Id, alreadyApplied: true)
                : Conflict("This deposit-application idempotency key was already used with different details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var folio = await LockFolioAsync(request.FolioId, ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        var inFlightPrior = await _db.HotelFolioDepositApplications.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (inFlightPrior is not null)
            return inFlightPrior.RequestHash == hash
                ? Success(inFlightPrior.Id, alreadyApplied: true)
                : Conflict("This deposit-application idempotency key was already used with different details.");
        if (folio.Status != "Open")
            return Conflict("Deposits can only be applied to an open folio.");
        var payment = await _db.FolioPayments.FirstOrDefaultAsync(item =>
            item.Id == request.PaymentId && item.FolioId == folio.Id, ct);
        if (payment is null)
            return NotFound("Deposit payment not found on this folio.");
        if (!payment.IsDeposit || payment.Status is not ("Posted" or "Refunded"))
            return Conflict("Only a posted reservation deposit can be applied.");
        var depositAvailable = await RemainingDepositAsync(payment.Id, payment.Amount, ct);
        if (request.Amount > depositAvailable)
            return Conflict("Deposit application exceeds the unrefunded, unapplied deposit amount.");

        var reservation = await _db.HotelReservations.FirstOrDefaultAsync(
            item => item.Id == folio.ReservationId, ct);
        if (reservation is null)
            return Conflict("The folio reservation is missing.");
        var arOutstanding = await OutstandingReceivableAsync(folio.Id, ct);
        if (request.Amount > arOutstanding)
            return Conflict("Deposit application cannot exceed the folio's unpaid charges.");
        var liabilityAccountId = await DepositLiabilityAccountIdAsync(payment, ct);
        var receivable = await HotelReceivableAsync(reservation.VenueId, ct);
        if (liabilityAccountId is null || receivable is null)
            return Conflict("The deposit liability or HOTEL-AR account mapping is unavailable.");
        var (businessDate, dateError) = await VenueLocalDateAsync(reservation.VenueId, ct);
        if (dateError is not null || businessDate is null)
            return Conflict(dateError ?? "Venue-local date could not be determined.");
        var journal = await _ledger.PostJournalAsync(
            reservation.VenueId,
            businessDate.Value,
            request.IdempotencyKey,
            "hotel_deposit_application",
            request.PaymentId,
            "Apply advance deposit to hotel receivable",
            [
                new JournalLineRequest(liabilityAccountId.Value, request.Amount, 0m, "Release guest deposit liability"),
                new JournalLineRequest(receivable.Id, 0m, request.Amount, "Settle hotel guest receivable")
            ],
            ct);
        if (!journal.Success || journal.Id is null)
            return Conflict(journal.Error ?? "Deposit application could not be posted to Finance.");

        var application = new HotelFolioDepositApplication
        {
            Id = Guid.NewGuid(),
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            PaymentId = payment.Id,
            Amount = request.Amount,
            JournalEntryId = journal.Id.Value,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            AppliedAt = DateTimeOffset.UtcNow
        };
        _db.HotelFolioDepositApplications.Add(application);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(application.Id);
    }

    public async Task<HotelFolioOperationResult> RefundPaymentAsync(
        RefundHotelFolioPaymentRequest request,
        CancellationToken ct)
    {
        if (!ValidMovement(request.IdempotencyKey, request.Amount) ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500)
            return Invalid("Refund amount, reason, or idempotency key is invalid.");
        var hash = Hash(new
        {
            request.PaymentId,
            request.Amount,
            request.AssetAccountId,
            Reason = request.Reason.Trim()
        });
        var prior = await _db.HotelFolioRefunds.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
            return prior.RequestHash == hash
                ? Success(prior.Id, alreadyApplied: true)
                : Conflict("This refund idempotency key was already used with different details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var payment = await _db.FolioPayments
            .FromSqlInterpolated($"SELECT * FROM folio_payments WHERE id = {request.PaymentId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (payment is null)
            return NotFound("Folio payment not found.");
        var inFlightPrior = await _db.HotelFolioRefunds.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (inFlightPrior is not null)
            return inFlightPrior.RequestHash == hash
                ? Success(inFlightPrior.Id, alreadyApplied: true)
                : Conflict("This refund idempotency key was already used with different details.");
        if (payment.Status is not ("Posted" or "Refunded"))
            return Conflict("Only a posted folio payment can be refunded.");
        var folio = await LockFolioAsync(payment.FolioId, ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        if (folio.Status != "Open")
            return Conflict("Payments can only be refunded while the folio is open.");
        var paymentRemaining = payment.IsDeposit
            ? await RemainingDepositAsync(payment.Id, payment.Amount, ct)
            : await RemainingPaymentAsync(payment.Id, payment.Amount, ct);
        if (request.Amount > paymentRemaining)
            return Conflict(payment.IsDeposit
                ? "Refund exceeds the unrefunded, unapplied deposit amount."
                : "Refund exceeds the remaining amount on this folio payment.");

        var reservation = await _db.HotelReservations.FirstOrDefaultAsync(
            item => item.Id == folio.ReservationId, ct);
        if (reservation is null)
            return Conflict("The folio reservation is missing.");
        var asset = await _db.ChartOfAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == request.AssetAccountId &&
                account.IsActive && account.AccountType == "Asset" &&
                account.NormalBalance == "Debit" &&
                (account.VenueId == null || account.VenueId == reservation.VenueId), ct);
        if (asset is null)
            return Conflict("Select an active debit-normal Asset account for the refund.");
        var debitAccountId = payment.IsDeposit
            ? await DepositLiabilityAccountIdAsync(payment, ct)
            : (await HotelReceivableAsync(reservation.VenueId, ct))?.Id;
        if (debitAccountId is null)
            return Conflict(payment.IsDeposit
                ? "The deposit liability account mapping is unavailable."
                : "The HOTEL-AR account is unavailable.");
        var (businessDate, dateError) = await VenueLocalDateAsync(reservation.VenueId, ct);
        if (dateError is not null || businessDate is null)
            return Conflict(dateError ?? "Venue-local date could not be determined.");
        var refundId = Guid.NewGuid();
        var journal = await _ledger.PostJournalAsync(
            reservation.VenueId,
            businessDate.Value,
            request.IdempotencyKey,
            payment.IsDeposit ? "hotel_deposit_refund" : "hotel_folio_refund",
            refundId,
            request.Reason.Trim(),
            [
                new JournalLineRequest(debitAccountId.Value, request.Amount, 0m,
                    payment.IsDeposit ? "Refund guest deposit liability" : "Reverse hotel guest receivable"),
                new JournalLineRequest(asset.Id, 0m, request.Amount, "Refund paid from selected asset account")
            ],
            ct);
        if (!journal.Success || journal.Id is null)
            return Conflict(journal.Error ?? "Folio refund could not be posted to Finance.");

        var refund = new HotelFolioRefund
        {
            Id = refundId,
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            PaymentId = payment.Id,
            Amount = request.Amount,
            Reason = request.Reason.Trim(),
            JournalEntryId = journal.Id.Value,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.HotelFolioRefunds.Add(refund);
        var refundedTotal = await _db.HotelFolioRefunds
            .Where(item => item.PaymentId == payment.Id)
            .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
        if (refundedTotal + request.Amount == payment.Amount)
            payment.Status = "Refunded";
        folio.Balance += request.Amount;
        reservation.Balance += request.Amount;
        if (payment.IsDeposit)
            reservation.DepositCollectedAmount -= request.Amount;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(refund.Id);
    }

    public async Task<HotelFolioOperationResult> RequestAdjustmentAsync(
        RequestHotelFolioAdjustmentRequest request,
        CancellationToken ct)
    {
        var actionType = request.ActionType?.Trim();
        var reason = request.Reason?.Trim() ?? string.Empty;
        var description = request.Description?.Trim() ?? string.Empty;
        if (!ValidIdempotencyKey(request.IdempotencyKey) ||
            request.RequestedByUserId == Guid.Empty ||
            reason.Length is < 1 or > 500 ||
            description.Length is < 1 or > 250 ||
            (actionType == "Adjustment" &&
             (request.FolioWindowId is null || request.ChargeCodeId is null ||
              request.ChargeId is not null || request.Amount == 0 ||
              decimal.Round(request.Amount, 4) != request.Amount)) ||
            (actionType == "Void" &&
             (request.ChargeId is null || request.FolioWindowId is not null ||
              request.ChargeCodeId is not null || request.Amount != 0)) ||
            actionType is not ("Adjustment" or "Void"))
            return Invalid("Adjustment or void details, reason, and idempotency key are invalid.");
        var hash = Hash(new
        {
            request.FolioId,
            ActionType = actionType,
            request.FolioWindowId,
            request.ChargeCodeId,
            request.ChargeId,
            request.Amount,
            Description = description,
            Reason = reason,
            request.RequestedByUserId
        });
        var prior = await _db.HotelFolioAdjustmentRequests.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
            return prior.RequestHash == hash
                ? Success(prior.Id, alreadyApplied: true)
                : Conflict("This adjustment idempotency key was already used with different details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var folio = await LockFolioAsync(request.FolioId, ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        var inFlightPrior = await _db.HotelFolioAdjustmentRequests.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (inFlightPrior is not null)
            return inFlightPrior.RequestHash == hash
                ? Success(inFlightPrior.Id, alreadyApplied: true)
                : Conflict("This adjustment idempotency key was already used with different details.");
        if (folio.Status != "Open")
            return Conflict("Adjustments can only be requested on an open folio.");
        if (actionType == "Adjustment")
        {
            var window = await _db.HotelFolioWindows.AsNoTracking().FirstOrDefaultAsync(item =>
                item.Id == request.FolioWindowId && item.FolioId == folio.Id && item.Status == "Open", ct);
            var code = await _db.HotelChargeCodes.AsNoTracking().FirstOrDefaultAsync(item =>
                item.Id == request.ChargeCodeId && item.VenueId ==
                    _db.HotelReservations.Where(reservation => reservation.Id == folio.ReservationId)
                        .Select(reservation => reservation.VenueId).FirstOrDefault() &&
                item.IsActive && item.RequiresApprovalForAdjustment &&
                item.Category != HotelChargeCategory.DepositLiability &&
                item.Category != HotelChargeCategory.Tax, ct);
            if (window is null || code is null)
                return Conflict("Select an open folio window and a charge code configured for approved adjustments.");
            var revenueAccount = await _db.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(account =>
                account.Id == code.GlAccountId && account.IsActive &&
                account.AccountType == "Revenue" && account.NormalBalance == "Credit", ct);
            if (revenueAccount is null)
                return Conflict("The adjustment charge code must map to an active credit-normal Revenue account.");
        }
        else
        {
            var charge = await _db.FolioCharges.AsNoTracking().FirstOrDefaultAsync(item =>
                item.Id == request.ChargeId && item.FolioId == folio.Id &&
                item.VoidedAt == null && item.JournalEntryId != null, ct);
            if (charge is null)
                return Conflict("Only a posted, non-voided charge on this folio can be submitted for void approval.");
        }

        var adjustment = new HotelFolioAdjustmentRequest
        {
            Id = Guid.NewGuid(),
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            ActionType = actionType!,
            FolioWindowId = request.FolioWindowId,
            ChargeCodeId = request.ChargeCodeId,
            ChargeId = request.ChargeId,
            Amount = request.Amount,
            Description = description,
            Reason = reason,
            Status = "Pending",
            RequestedByUserId = request.RequestedByUserId,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.HotelFolioAdjustmentRequests.Add(adjustment);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(adjustment.Id);
    }

    public async Task<HotelFolioOperationResult> DecideAdjustmentAsync(
        DecideHotelFolioAdjustmentRequest request,
        CancellationToken ct)
    {
        if (request.AdjustmentRequestId == Guid.Empty || request.DecidedByUserId == Guid.Empty ||
            request.DecisionReason?.Trim().Length > 500 ||
            (!request.Approve && string.IsNullOrWhiteSpace(request.DecisionReason)))
            return Invalid("A valid decision and rejection reason are required.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var adjustment = await _db.HotelFolioAdjustmentRequests
            .FromSqlInterpolated($"SELECT * FROM hotel_folio_adjustment_requests WHERE id = {request.AdjustmentRequestId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (adjustment is null)
            return NotFound("Folio adjustment request not found.");
        if (adjustment.Status != "Pending")
            return adjustment.Status == (request.Approve ? "Approved" : "Rejected")
                ? Success(adjustment.Id, alreadyApplied: true)
                : Conflict("This folio adjustment request has already received a different decision.");
        if (request.Approve && adjustment.RequestedByUserId == request.DecidedByUserId)
            return Conflict("The person who requested an adjustment or void cannot approve it.");
        var folio = await LockFolioAsync(adjustment.FolioId, ct);
        if (folio is null || folio.Status != "Open")
            return Conflict("The adjustment requires an open folio.");
        if (!request.Approve)
        {
            adjustment.Status = "Rejected";
            adjustment.DecidedByUserId = request.DecidedByUserId;
            adjustment.DecisionReason = request.DecisionReason!.Trim();
            adjustment.DecidedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(adjustment.Id);
        }

        var reservation = await _db.HotelReservations.FirstOrDefaultAsync(
            item => item.Id == folio.ReservationId, ct);
        if (reservation is null)
            return Conflict("The folio reservation is missing.");
        var receivable = await HotelReceivableAsync(reservation.VenueId, ct);
        if (receivable is null)
            return Conflict("Configure an active debit-normal Asset account with code HOTEL-AR.");
        var (businessDate, dateError) = await VenueLocalDateAsync(reservation.VenueId, ct);
        if (dateError is not null || businessDate is null)
            return Conflict(dateError ?? "Venue-local date could not be determined.");

        JournalEntryResult journalResult;
        if (adjustment.ActionType == "Adjustment")
        {
            var code = await _db.HotelChargeCodes.AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == adjustment.ChargeCodeId && item.VenueId == reservation.VenueId &&
                    item.IsActive && item.RequiresApprovalForAdjustment, ct);
            var revenue = code is null ? null : await _db.ChartOfAccounts.AsNoTracking()
                .FirstOrDefaultAsync(account => account.Id == code.GlAccountId && account.IsActive &&
                    account.AccountType == "Revenue" && account.NormalBalance == "Credit", ct);
            if (code is null || revenue is null)
                return Conflict("The approved adjustment's charge code or Revenue mapping is no longer active.");
            var amount = Math.Abs(adjustment.Amount);
            var lines = adjustment.Amount > 0
                ? new[]
                {
                    new JournalLineRequest(receivable.Id, amount, 0m, "Approved hotel folio adjustment"),
                    new JournalLineRequest(revenue.Id, 0m, amount, adjustment.Description)
                }
                : new[]
                {
                    new JournalLineRequest(revenue.Id, amount, 0m, "Approved hotel folio credit adjustment"),
                    new JournalLineRequest(receivable.Id, 0m, amount, adjustment.Description)
                };
            journalResult = await PostHotelJournalAsync(
                reservation, businessDate.Value, adjustment, "hotel_folio_adjustment",
                adjustment.Description, lines, ct);
            if (!journalResult.Success || journalResult.Id is null)
                return Conflict(journalResult.Error ?? "Approved adjustment could not be posted to Finance.");
            var charge = new FolioCharge
            {
                Id = Guid.NewGuid(),
                TenantId = folio.TenantId,
                FolioId = folio.Id,
                FolioWindowId = adjustment.FolioWindowId!.Value,
                ChargeCodeId = code.Id,
                JournalEntryId = journalResult.Id,
                IdempotencyKey = adjustment.IdempotencyKey,
                BusinessDate = businessDate.Value,
                Description = adjustment.Description,
                ChargeType = "Adjustment",
                Amount = adjustment.Amount,
                AdjustmentReason = adjustment.Reason,
                ApprovedByUserId = request.DecidedByUserId,
                PostedAt = DateTimeOffset.UtcNow
            };
            _db.FolioCharges.Add(charge);
            adjustment.PostedChargeId = charge.Id;
            folio.Balance += adjustment.Amount;
            reservation.Balance += adjustment.Amount;
        }
        else
        {
            var charge = await _db.FolioCharges
                .FromSqlInterpolated($"SELECT * FROM folio_charges WHERE id = {adjustment.ChargeId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (charge is null || charge.FolioId != folio.Id ||
                charge.VoidedAt is not null || charge.JournalEntryId is null ||
                charge.ChargeCodeId is not Guid chargeCodeId)
                return Conflict("The charge is no longer eligible for void approval.");
            var code = await _db.HotelChargeCodes.AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == chargeCodeId &&
                    item.VenueId == reservation.VenueId && item.IsActive, ct);
            var revenue = code is null ? null : await _db.ChartOfAccounts.AsNoTracking()
                .FirstOrDefaultAsync(account => account.Id == code.GlAccountId && account.IsActive &&
                    account.AccountType == "Revenue" && account.NormalBalance == "Credit", ct);
            if (revenue is null)
                return Conflict("The charge's Revenue mapping is no longer active.");
            var amount = Math.Abs(charge.Amount);
            var lines = charge.Amount > 0
                ? new[]
                {
                    new JournalLineRequest(revenue.Id, amount, 0m, "Approved hotel charge void"),
                    new JournalLineRequest(receivable.Id, 0m, amount, "Reverse hotel guest receivable")
                }
                : new[]
                {
                    new JournalLineRequest(receivable.Id, amount, 0m, "Reverse hotel guest credit"),
                    new JournalLineRequest(revenue.Id, 0m, amount, "Approved hotel credit void")
                };
            journalResult = await PostHotelJournalAsync(
                reservation, businessDate.Value, adjustment, "hotel_folio_void",
                adjustment.Reason, lines, ct);
            if (!journalResult.Success || journalResult.Id is null)
                return Conflict(journalResult.Error ?? "Approved charge void could not be posted to Finance.");
            charge.VoidedAt = DateTimeOffset.UtcNow;
            charge.VoidReason = adjustment.Reason;
            charge.ApprovedByUserId = request.DecidedByUserId;
            folio.Balance -= charge.Amount;
            reservation.Balance -= charge.Amount;
        }

        adjustment.Status = "Approved";
        adjustment.DecidedByUserId = request.DecidedByUserId;
        adjustment.DecisionReason = request.DecisionReason?.Trim();
        adjustment.JournalEntryId = journalResult.Id;
        adjustment.DecidedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(adjustment.Id);
    }

    public async Task<HotelFolioOperationResult> SettleToCityLedgerAsync(
        SettleHotelFolioToCityLedgerRequest request,
        CancellationToken ct)
    {
        if (!ValidIdempotencyKey(request.IdempotencyKey) || request.SettledByUserId == Guid.Empty)
            return Invalid("A settlement idempotency key and authenticated actor are required.");
        var hash = Hash(new { request.FolioId, request.DueDate });
        var prior = await _db.HotelFolioSettlements.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
            return prior.RequestHash == hash
                ? Success(prior.Id, alreadyApplied: true)
                : Conflict("This settlement idempotency key was already used with different details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var folio = await LockFolioAsync(request.FolioId, ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        var inFlightPrior = await _db.HotelFolioSettlements.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (inFlightPrior is not null)
            return inFlightPrior.RequestHash == hash
                ? Success(inFlightPrior.Id, alreadyApplied: true)
                : Conflict("This settlement idempotency key was already used with different details.");
        if (folio.Status != "Open")
            return Conflict("Only an open folio can be settled to a city ledger.");
        if (folio.Balance <= 0m)
            return Conflict("City-ledger settlement requires a positive outstanding folio balance.");
        if (await HasUnappliedDepositAsync(folio.Id, ct))
            return Conflict("Apply or refund all outstanding guest deposits before city-ledger settlement.");
        if (await _db.HotelFolioAdjustmentRequests.AnyAsync(item =>
                item.FolioId == folio.Id && item.Status == "Pending", ct))
            return Conflict("Resolve pending adjustment or void approvals before settlement.");

        var reservation = await _db.HotelReservations.FirstOrDefaultAsync(
            item => item.Id == folio.ReservationId, ct);
        var guest = reservation is null ? null : await _db.HotelGuests.FirstOrDefaultAsync(
            item => item.Id == reservation.GuestId, ct);
        var corporate = guest?.CorporateAccountId is Guid corporateId
            ? await _db.HotelCorporateAccounts.FirstOrDefaultAsync(item =>
                item.Id == corporateId && item.IsActive, ct)
            : null;
        if (reservation is null || corporate?.CustomerId is not Guid customerId)
            return Conflict("Link the guest's active corporate account to a Finance customer before city-ledger settlement.");
        var receivable = await HotelReceivableAsync(reservation.VenueId, ct);
        var revenueAccountId = await _db.HotelChargeCodes.AsNoTracking()
            .Where(code => code.VenueId == reservation.VenueId && code.IsActive &&
                code.Category == HotelChargeCategory.RoomRevenue)
            .Select(code => (Guid?)code.GlAccountId)
            .FirstOrDefaultAsync(ct);
        if (receivable is null || revenueAccountId is null)
            return Conflict("Configure HOTEL-AR and an active RoomRevenue charge code before city-ledger settlement.");
        var (businessDate, dateError) = await VenueLocalDateAsync(reservation.VenueId, ct);
        if (dateError is not null || businessDate is null)
            return Conflict(dateError ?? "Venue-local date could not be determined.");
        var invoiceIdempotencyKey = request.IdempotencyKey;
        var invoice = await _financeService.CreateHotelCityLedgerInvoiceAsync(
            new CreateHotelCityLedgerInvoiceRequest(
                invoiceIdempotencyKey,
                customerId,
                reservation.VenueId,
                $"PMS-{folio.Id:N}",
                folio.CurrencyCode,
                businessDate.Value,
                folio.Balance,
                request.DueDate,
                receivable.Id,
                revenueAccountId.Value,
                $"PMS city-ledger settlement for reservation {reservation.Id:N}; revenue is recognized by folio charges."),
            ct);
        if (!invoice.Success || invoice.Id is null)
            return Conflict(invoice.Error ?? "The Finance AR invoice could not be created.");

        var settlement = new HotelFolioSettlement
        {
            Id = Guid.NewGuid(),
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            SettlementType = "CityLedger",
            Amount = folio.Balance,
            ArInvoiceId = invoice.Id,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            SettledAt = DateTimeOffset.UtcNow
        };
        _db.HotelFolioSettlements.Add(settlement);
        folio.Balance = 0m;
        folio.Status = "Closed";
        reservation.Balance = 0m;
        await CloseWindowsAsync(folio.Id, ct);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(settlement.Id, invoice.AlreadyApplied);
    }

    public async Task<HotelFolioOperationResult> CloseSettledFolioAsync(
        CloseHotelFolioRequest request,
        CancellationToken ct)
    {
        if (!ValidIdempotencyKey(request.IdempotencyKey) || request.ClosedByUserId == Guid.Empty)
            return Invalid("A closure idempotency key and authenticated actor are required.");
        var hash = Hash(new { request.FolioId, Type = "DirectPayment" });
        var prior = await _db.HotelFolioSettlements.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (prior is not null)
            return prior.RequestHash == hash
                ? Success(prior.Id, alreadyApplied: true)
                : Conflict("This closure idempotency key was already used with different details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var folio = await LockFolioAsync(request.FolioId, ct);
        if (folio is null)
            return NotFound("Guest folio not found.");
        var inFlightPrior = await _db.HotelFolioSettlements.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (inFlightPrior is not null)
            return inFlightPrior.RequestHash == hash
                ? Success(inFlightPrior.Id, alreadyApplied: true)
                : Conflict("This closure idempotency key was already used with different details.");
        if (folio.Status == "Closed")
            return Success(folio.Id, alreadyApplied: true);
        if (folio.Balance != 0m)
            return Conflict("Settle the folio balance to zero before closing it.");
        if (await HasUnappliedDepositAsync(folio.Id, ct))
            return Conflict("Apply or refund all outstanding guest deposits before closing the folio.");
        if (await _db.HotelFolioAdjustmentRequests.AnyAsync(item =>
                item.FolioId == folio.Id && item.Status == "Pending", ct))
            return Conflict("Resolve pending adjustment or void approvals before closing the folio.");

        var settlement = new HotelFolioSettlement
        {
            Id = Guid.NewGuid(),
            TenantId = folio.TenantId,
            FolioId = folio.Id,
            SettlementType = "DirectPayment",
            Amount = 0m,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            SettledAt = DateTimeOffset.UtcNow
        };
        _db.HotelFolioSettlements.Add(settlement);
        folio.Status = "Closed";
        await CloseWindowsAsync(folio.Id, ct);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(settlement.Id);
    }

    public async Task<object?> GetFolioDetailsAsync(Guid folioId, CancellationToken ct)
    {
        var folio = await _db.GuestFolios.AsNoTracking()
            .Where(item => item.Id == folioId)
            .Select(item => new
            {
                item.Id,
                item.ReservationId,
                item.CurrencyCode,
                item.Balance,
                item.Status
            })
            .FirstOrDefaultAsync(ct);
        if (folio is null)
            return null;
        var charges = await _db.FolioCharges.AsNoTracking()
            .Where(item => item.FolioId == folioId)
            .OrderBy(item => item.BusinessDate)
            .ThenBy(item => item.PostedAt)
            .Select(item => new
            {
                item.Id, item.FolioWindowId, item.ChargeCodeId, item.Description,
                item.ChargeType, item.Amount, item.BusinessDate, item.AdjustmentReason,
                item.ApprovedByUserId, item.VoidedAt, item.VoidReason, item.PostedAt
            })
            .ToListAsync(ct);
        var payments = await _db.FolioPayments.AsNoTracking()
            .Where(item => item.FolioId == folioId)
            .OrderBy(item => item.CreatedAt)
            .Select(item => new
            {
                item.Id, item.FolioWindowId, item.Amount, item.CurrencyCode,
                item.PaymentMethod, item.Status, item.IsDeposit, item.CreatedAt,
                RefundedAmount = _db.HotelFolioRefunds.Where(refund => refund.PaymentId == item.Id)
                    .Sum(refund => (decimal?)refund.Amount) ?? 0m,
                AppliedDepositAmount = _db.HotelFolioDepositApplications.Where(application =>
                    application.PaymentId == item.Id).Sum(application => (decimal?)application.Amount) ?? 0m
            })
            .ToListAsync(ct);
        var adjustments = await _db.HotelFolioAdjustmentRequests.AsNoTracking()
            .Where(item => item.FolioId == folioId)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new
            {
                item.Id, item.ActionType, item.Status, item.Description, item.Amount,
                item.Reason, item.DecisionReason, item.RequestedByUserId,
                item.DecidedByUserId, item.CreatedAt, item.DecidedAt
            })
            .ToListAsync(ct);
        var settlement = await _db.HotelFolioSettlements.AsNoTracking()
            .Where(item => item.FolioId == folioId)
            .Select(item => new
            {
                item.Id, item.SettlementType, item.Amount,
                item.ArInvoiceId, item.SettledAt
            })
            .FirstOrDefaultAsync(ct);
        return new { Folio = folio, Charges = charges, Payments = payments, Adjustments = adjustments, Settlement = settlement };
    }

    private async Task<JournalEntryResult> PostHotelJournalAsync(
        HotelReservation reservation,
        DateOnly businessDate,
        HotelFolioAdjustmentRequest adjustment,
        string sourceType,
        string description,
        IReadOnlyList<JournalLineRequest> lines,
        CancellationToken ct)
    {
        var result = await _ledger.PostJournalAsync(
            reservation.VenueId,
            businessDate,
            adjustment.IdempotencyKey,
            sourceType,
            adjustment.Id,
            description,
            lines,
            ct);
        return new JournalEntryResult(result.Success, result.Error, result.Id);
    }

    private async Task<GuestFolio?> LockFolioAsync(Guid folioId, CancellationToken ct) =>
        await _db.GuestFolios
            .FromSqlInterpolated($"SELECT * FROM guest_folios WHERE id = {folioId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);

    private async Task<decimal> RemainingDepositAsync(Guid paymentId, decimal paymentAmount, CancellationToken ct)
    {
        var applied = await _db.HotelFolioDepositApplications
            .Where(item => item.PaymentId == paymentId)
            .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
        var refunded = await _db.HotelFolioRefunds
            .Where(item => item.PaymentId == paymentId)
            .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
        return paymentAmount - applied - refunded;
    }

    private async Task<decimal> RemainingPaymentAsync(Guid paymentId, decimal paymentAmount, CancellationToken ct)
    {
        var refunded = await _db.HotelFolioRefunds
            .Where(item => item.PaymentId == paymentId)
            .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
        return paymentAmount - refunded;
    }

    private async Task<bool> HasUnappliedDepositAsync(Guid folioId, CancellationToken ct)
    {
        var deposits = await _db.FolioPayments.AsNoTracking()
            .Where(item => item.FolioId == folioId && item.IsDeposit &&
                (item.Status == "Posted" || item.Status == "Refunded"))
            .Select(item => new { item.Id, item.Amount })
            .ToListAsync(ct);
        foreach (var deposit in deposits)
            if (await RemainingDepositAsync(deposit.Id, deposit.Amount, ct) > 0m)
                return true;
        return false;
    }

    private async Task<decimal> OutstandingReceivableAsync(Guid folioId, CancellationToken ct)
    {
        var charges = await _db.FolioCharges.AsNoTracking()
            .Where(item => item.FolioId == folioId && item.VoidedAt == null)
            .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
        var payments = await _db.FolioPayments.AsNoTracking()
            .Where(item => item.FolioId == folioId && !item.IsDeposit &&
                (item.Status == "Posted" || item.Status == "Refunded"))
            .Select(item => new { item.Id, item.Amount })
            .ToListAsync(ct);
        var netPayments = 0m;
        foreach (var payment in payments)
            netPayments += await RemainingPaymentAsync(payment.Id, payment.Amount, ct);
        return Math.Max(0m, charges - netPayments);
    }

    private async Task<Guid?> DepositLiabilityAccountIdAsync(FolioPayment payment, CancellationToken ct)
    {
        if (!payment.IsDeposit || payment.JournalEntryId is not Guid journalId)
            return null;
        return await _db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == journalId && line.Credit > 0m)
            .Select(line => (Guid?)line.AccountId)
            .SingleOrDefaultAsync(ct);
    }

    private async Task CloseWindowsAsync(Guid folioId, CancellationToken ct)
    {
        var windows = await _db.HotelFolioWindows
            .Where(item => item.FolioId == folioId && item.Status == "Open")
            .ToListAsync(ct);
        foreach (var window in windows)
            window.Status = "Closed";
    }

    private static bool ValidMovement(Guid key, decimal amount) =>
        ValidIdempotencyKey(key) && amount > 0m && decimal.Round(amount, 4) == amount;

    private sealed record JournalEntryResult(bool Success, string? Error, Guid? Id);
}

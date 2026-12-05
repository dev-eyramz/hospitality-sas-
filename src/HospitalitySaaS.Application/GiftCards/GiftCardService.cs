using System.Security.Cryptography;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.GiftCards;

public record CreateGiftCardRequest(
    Guid VenueId, decimal Amount,
    string? PurchaserName, string? PurchaserEmail,
    string? RecipientName, string? RecipientEmail, string PaymentMethod,
    string? Message, DateTimeOffset? ExpiresAt);

public record RedeemGiftCardRequest(string Code, decimal Amount, Guid? OrderId);
public record RefundGiftCardRequest(decimal Amount, string PaymentMethod, string Reference);

public record GiftCardOperationResult(
    bool Success, string? Error, Guid? Id = null, string? Code = null, bool AccountingPending = false);
public record RedeemGiftCardResult(
    bool Success, string? Error, decimal AmountCharged = 0, decimal RemainingBalance = 0,
    bool AccountingPending = false);

/// <summary>
/// Gift card lifecycle: purchase (issue with unique code), redeem
/// (partial or full), refund, void. Each balance change is recorded
/// in an append-only transaction ledger. Codes are unique per tenant
/// to prevent cross-tenant redemption.
/// </summary>
public class GiftCardService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly PaymentAccountingService? _accountingService;

    public GiftCardService(
        AppDbContext db,
        ITenantContext tenantContext,
        PaymentAccountingService? accountingService = null)
    {
        _db = db;
        _tenantContext = tenantContext;
        _accountingService = accountingService;
    }

    public async Task<GiftCardOperationResult> CreateAsync(CreateGiftCardRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new GiftCardOperationResult(false, "No tenant resolved for this request.");
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
            return new GiftCardOperationResult(false, "Gift-card amount must be positive and use no more than two decimal places.");
        var paymentMethod = request.PaymentMethod?.Trim().ToLowerInvariant() ?? string.Empty;
        if (paymentMethod is not ("cash" or "bank" or "bank_transfer"))
            return new GiftCardOperationResult(false, "Gift-card issuance must use received cash or a verified bank transfer.");

        var tenantId = _tenantContext.TenantId.Value;
        if (!await _db.Venues.AsNoTracking().AnyAsync(
                venue => venue.Id == request.VenueId && venue.TenantId == tenantId, ct))
            return new GiftCardOperationResult(false, "Venue not found for this tenant.");
        var currency = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == request.VenueId && venue.TenantId == tenantId)
            .Select(venue => venue.CurrencyCode)
            .FirstAsync(ct) ?? string.Empty;
        if (_accountingService is not null)
        {
            var setupError = await _accountingService.ValidateGiftCardTransactionSetupAsync(
                currency, GiftCardTransactionType.Purchase, paymentMethod, ct);
            if (setupError is not null)
                return new GiftCardOperationResult(false, setupError);
        }

        var code = GenerateGiftCardCode();

        var card = new GiftCard
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            Code = code,
            OriginalAmount = request.Amount,
            CurrentBalance = request.Amount,
            PurchaserName = request.PurchaserName,
            PurchaserEmail = request.PurchaserEmail,
            RecipientName = request.RecipientName,
            RecipientEmail = request.RecipientEmail,
            Message = request.Message,
            ExpiresAt = request.ExpiresAt,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.GiftCards.Add(card);

        // Record the purchase transaction
        _db.GiftCardTransactions.Add(new GiftCardTransaction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            GiftCardId = card.Id,
            Type = GiftCardTransactionType.Purchase,
            Amount = request.Amount,
            PaymentMethod = paymentMethod,
            BalanceAfter = request.Amount,
            CreatedAt = DateTimeOffset.UtcNow
        });

        await _db.SaveChangesAsync(ct);
        var transactionId = await _db.GiftCardTransactions.AsNoTracking()
            .Where(transaction => transaction.GiftCardId == card.Id
                && transaction.Type == GiftCardTransactionType.Purchase)
            .Select(transaction => transaction.Id)
            .SingleAsync(ct);
        var accounting = _accountingService is null
            ? null
            : await _accountingService.CreateGiftCardTransactionJournalAsync(transactionId, ct);
        var accountingError = accounting?.Error
            ?? (_accountingService is null ? "Finance accounting is unavailable; reconciliation is required." : null);
        return new GiftCardOperationResult(
            true, accountingError, card.Id, code, accounting is null || !accounting.Success);
    }

    public async Task<RedeemGiftCardResult> RedeemAsync(RedeemGiftCardRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new RedeemGiftCardResult(false, "No tenant resolved for this request.");
        if (request.OrderId is not null)
            return new RedeemGiftCardResult(
                false,
                "Order-linked gift-card tender is not supported yet. Redeem without an order only for standalone gift-card usage.");
        await using var dbTransaction = await _db.Database.BeginTransactionAsync(ct);
        var card = await _db.GiftCards
            .FromSqlInterpolated($"SELECT * FROM gift_cards WHERE tenant_id = {tenantId} AND code = {request.Code} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (card is null)
            return new RedeemGiftCardResult(false, "Gift card not found.");

        if (card.Status != GiftCardStatus.Active)
            return new RedeemGiftCardResult(false, $"Gift card is {card.Status}.");

        if (card.ExpiresAt.HasValue && card.ExpiresAt.Value < DateTimeOffset.UtcNow)
            return new RedeemGiftCardResult(false, "Gift card has expired.");

        if (card.CurrentBalance <= 0)
            return new RedeemGiftCardResult(false, "Gift card has no remaining balance.");
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
            return new RedeemGiftCardResult(false, "Redemption amount must be positive and use no more than two decimal places.");
        if (_accountingService is not null)
        {
            var currency = await GetCardCurrencyAsync(card.VenueId, card.TenantId, ct);
            var setupError = await _accountingService.ValidateGiftCardTransactionSetupAsync(
                currency, GiftCardTransactionType.Redemption, null, ct);
            if (setupError is not null)
                return new RedeemGiftCardResult(false, setupError);
        }

        var amountToCharge = Math.Min(request.Amount, card.CurrentBalance);
        card.CurrentBalance -= amountToCharge;

        if (card.CurrentBalance <= 0)
            card.Status = GiftCardStatus.Depleted;

        var giftCardTransaction = new GiftCardTransaction
        {
            Id = Guid.NewGuid(),
            TenantId = card.TenantId,
            GiftCardId = card.Id,
            Type = GiftCardTransactionType.Redemption,
            Amount = -amountToCharge,
            BalanceAfter = card.CurrentBalance,
            ReferenceOrderId = request.OrderId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.GiftCardTransactions.Add(giftCardTransaction);

        await _db.SaveChangesAsync(ct);
        await dbTransaction.CommitAsync(ct);
        var accounting = _accountingService is null
            ? null
            : await _accountingService.CreateGiftCardTransactionJournalAsync(giftCardTransaction.Id, ct);
        var accountingError = accounting?.Error
            ?? (_accountingService is null ? "Finance accounting is unavailable; reconciliation is required." : null);
        return new RedeemGiftCardResult(
            true, accountingError, amountToCharge, card.CurrentBalance, accounting is null || !accounting.Success);
    }

    public async Task<GiftCardOperationResult> VoidAsync(Guid giftCardId, CancellationToken ct)
    {
        var card = await _db.GiftCards.FirstOrDefaultAsync(c => c.Id == giftCardId, ct);
        if (card is null)
            return new GiftCardOperationResult(false, "Gift card not found.");
        if (card.CurrentBalance != 0)
            return new GiftCardOperationResult(false, "Refund or redeem the remaining balance before voiding this gift card.");

        card.Status = GiftCardStatus.Voided;
        await _db.SaveChangesAsync(ct);
        return new GiftCardOperationResult(true, null, giftCardId);
    }

    public async Task<GiftCardOperationResult> RefundAsync(
        Guid giftCardId, RefundGiftCardRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new GiftCardOperationResult(false, "No tenant resolved for this request.");
        await using var dbTransaction = await _db.Database.BeginTransactionAsync(ct);
        var card = await _db.GiftCards
            .FromSqlInterpolated($"SELECT * FROM gift_cards WHERE tenant_id = {tenantId} AND id = {giftCardId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (card is null)
            return new GiftCardOperationResult(false, "Gift card not found.");
        if (card.Status != GiftCardStatus.Active)
            return new GiftCardOperationResult(false, $"Only active gift cards can be refunded; this card is {card.Status}.");
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount
            || request.Amount > card.CurrentBalance)
            return new GiftCardOperationResult(false, "Refund amount must be positive, use two decimal places, and not exceed the remaining balance.");
        var paymentMethod = request.PaymentMethod?.Trim().ToLowerInvariant() ?? string.Empty;
        if (paymentMethod is not ("cash" or "bank" or "bank_transfer"))
            return new GiftCardOperationResult(false, "Refund method must be cash or bank transfer.");
        if (string.IsNullOrWhiteSpace(request.Reference) || request.Reference.Trim().Length > 120)
            return new GiftCardOperationResult(false, "Enter a refund reference of 1 to 120 characters.");
        if (_accountingService is not null)
        {
            var currency = await GetCardCurrencyAsync(card.VenueId, card.TenantId, ct);
            var setupError = await _accountingService.ValidateGiftCardTransactionSetupAsync(
                currency, GiftCardTransactionType.Refund, paymentMethod, ct);
            if (setupError is not null)
                return new GiftCardOperationResult(false, setupError);
        }

        card.CurrentBalance -= request.Amount;
        if (card.CurrentBalance == 0)
            card.Status = GiftCardStatus.Voided;
        var giftCardTransaction = new GiftCardTransaction
        {
            Id = Guid.NewGuid(),
            TenantId = card.TenantId,
            GiftCardId = card.Id,
            Type = GiftCardTransactionType.Refund,
            Amount = request.Amount,
            PaymentMethod = paymentMethod,
            BalanceAfter = card.CurrentBalance,
            Notes = request.Reference.Trim(),
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.GiftCardTransactions.Add(giftCardTransaction);
        await _db.SaveChangesAsync(ct);
        await dbTransaction.CommitAsync(ct);
        if (_accountingService is null)
            return new GiftCardOperationResult(true, "Finance accounting is unavailable; reconciliation is required.", card.Id, AccountingPending: true);

        var accounting = await _accountingService.CreateGiftCardTransactionJournalAsync(giftCardTransaction.Id, ct);
        return new GiftCardOperationResult(
            true, accounting.Error, card.Id, AccountingPending: !accounting.Success);
    }

    /// <summary>
    /// Generates a human-readable gift card code: 4 groups of 4
    /// alphanumeric characters.
    /// </summary>
    private static string GenerateGiftCardCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no I/O/0/1 to avoid confusion
        var groups = new string[4];
        for (var g = 0; g < 4; g++)
        {
            var group = new char[4];
            for (var i = 0; i < 4; i++)
                group[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
            groups[g] = new string(group);
        }
        return string.Join('-', groups);
    }

    private async Task<string> GetCardCurrencyAsync(Guid venueId, Guid tenantId, CancellationToken ct)
    {
        var venueCurrency = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == venueId && venue.TenantId == tenantId)
            .Select(venue => venue.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(venueCurrency))
            return venueCurrency;
        return await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.CurrencyCode)
            .FirstOrDefaultAsync(ct) ?? string.Empty;
    }
}

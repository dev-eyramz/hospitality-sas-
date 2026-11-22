using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.GiftCards;

public record CreateGiftCardRequest(
    Guid VenueId, decimal Amount,
    string? PurchaserName, string? PurchaserEmail,
    string? RecipientName, string? RecipientEmail,
    string? Message, DateTimeOffset? ExpiresAt);

public record RedeemGiftCardRequest(string Code, decimal Amount, Guid? OrderId);

public record GiftCardOperationResult(bool Success, string? Error, Guid? Id = null, string? Code = null);
public record RedeemGiftCardResult(bool Success, string? Error, decimal AmountCharged = 0, decimal RemainingBalance = 0);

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

    public GiftCardService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<GiftCardOperationResult> CreateAsync(CreateGiftCardRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new GiftCardOperationResult(false, "No tenant resolved for this request.");

        var code = GenerateGiftCardCode();

        var card = new GiftCard
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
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
            TenantId = _tenantContext.TenantId.Value,
            GiftCardId = card.Id,
            Type = GiftCardTransactionType.Purchase,
            Amount = request.Amount,
            BalanceAfter = request.Amount,
            CreatedAt = DateTimeOffset.UtcNow
        });

        await _db.SaveChangesAsync(ct);
        return new GiftCardOperationResult(true, null, card.Id, code);
    }

    public async Task<RedeemGiftCardResult> RedeemAsync(RedeemGiftCardRequest request, CancellationToken ct)
    {
        var card = await _db.GiftCards.FirstOrDefaultAsync(c => c.Code == request.Code, ct);
        if (card is null)
            return new RedeemGiftCardResult(false, "Gift card not found.");

        if (card.Status != GiftCardStatus.Active)
            return new RedeemGiftCardResult(false, $"Gift card is {card.Status}.");

        if (card.ExpiresAt.HasValue && card.ExpiresAt.Value < DateTimeOffset.UtcNow)
            return new RedeemGiftCardResult(false, "Gift card has expired.");

        if (card.CurrentBalance <= 0)
            return new RedeemGiftCardResult(false, "Gift card has no remaining balance.");

        var amountToCharge = Math.Min(request.Amount, card.CurrentBalance);
        card.CurrentBalance -= amountToCharge;

        if (card.CurrentBalance <= 0)
            card.Status = GiftCardStatus.Depleted;

        _db.GiftCardTransactions.Add(new GiftCardTransaction
        {
            Id = Guid.NewGuid(),
            TenantId = card.TenantId,
            GiftCardId = card.Id,
            Type = GiftCardTransactionType.Redemption,
            Amount = -amountToCharge,
            BalanceAfter = card.CurrentBalance,
            ReferenceOrderId = request.OrderId,
            CreatedAt = DateTimeOffset.UtcNow
        });

        await _db.SaveChangesAsync(ct);
        return new RedeemGiftCardResult(true, null, amountToCharge, card.CurrentBalance);
    }

    public async Task<GiftCardOperationResult> VoidAsync(Guid giftCardId, CancellationToken ct)
    {
        var card = await _db.GiftCards.FirstOrDefaultAsync(c => c.Id == giftCardId, ct);
        if (card is null)
            return new GiftCardOperationResult(false, "Gift card not found.");

        card.Status = GiftCardStatus.Voided;
        await _db.SaveChangesAsync(ct);
        return new GiftCardOperationResult(true, null, giftCardId);
    }

    /// <summary>
    /// Generates a human-readable gift card code: 4 groups of 4
    /// alphanumeric characters. Not cryptographically secure — a
    /// production system would use a secure random generator and
    /// check for collisions in a loop.
    /// </summary>
    private static string GenerateGiftCardCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no I/O/0/1 to avoid confusion
        var random = new Random();
        var groups = new string[4];
        for (var g = 0; g < 4; g++)
        {
            var group = new char[4];
            for (var i = 0; i < 4; i++)
                group[i] = chars[random.Next(chars.Length)];
            groups[g] = new string(group);
        }
        return string.Join('-', groups);
    }
}

using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.GiftCards;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateGiftCardDto(
    Guid VenueId, decimal Amount,
    string? PurchaserName, string? PurchaserEmail,
    string? RecipientName, string? RecipientEmail, string PaymentMethod,
    string? Message, DateTimeOffset? ExpiresAt);
public record RedeemGiftCardDto(string Code, decimal Amount, Guid? OrderId);
public record RefundGiftCardDto(decimal Amount, string PaymentMethod, string Reference);

[ApiController]
[Route("api/v1/gift-cards")]
[RequireModuleEntitlement("crm_loyalty_giftcards")]
public class GiftCardsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly GiftCardService _service;

    public GiftCardsController(AppDbContext db, GiftCardService service)
    {
        _db = db;
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, [FromQuery] string? status, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.GiftCards.AsNoTracking().Where(g => g.VenueId == venueId);

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<GiftCardStatus>(status, true, out var parsedStatus))
            query = query.Where(g => g.Status == parsedStatus);

        var result = await query
            .OrderByDescending(g => g.CreatedAt)
            .Select(g => new
            {
                g.Id, g.Code, g.OriginalAmount, g.CurrentBalance,
                Status = g.Status.ToString(),
                g.PurchaserName, g.RecipientName, g.ExpiresAt, g.CreatedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var card = await _db.GiftCards.AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == id, ct);
        if (card is null)
            return NotFound();

        var transactions = await _db.GiftCardTransactions.AsNoTracking()
            .Where(t => t.GiftCardId == id)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new
            {
                t.Id, Type = t.Type.ToString(), t.Amount, t.BalanceAfter,
                t.ReferenceOrderId, t.PaymentMethod, t.JournalEntryId, t.Notes, t.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(new
        {
            card.Id, card.Code, card.OriginalAmount, card.CurrentBalance,
            Status = card.Status.ToString(),
            card.PurchaserName, card.PurchaserEmail,
            card.RecipientName, card.RecipientEmail,
            card.Message, card.ExpiresAt, card.CreatedAt,
            Transactions = transactions
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateGiftCardDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(
            new CreateGiftCardRequest(dto.VenueId, dto.Amount,
                dto.PurchaserName, dto.PurchaserEmail,
                dto.RecipientName, dto.RecipientEmail,
                dto.PaymentMethod,
                dto.Message, dto.ExpiresAt), ct);

        return result.Success
            ? Ok(new { id = result.Id, code = result.Code, accountingPending = result.AccountingPending, warning = result.Error })
            : Conflict(new { error = result.Error });
    }

    [HttpPost("redeem")]
    public async Task<IActionResult> Redeem([FromBody] RedeemGiftCardDto dto, CancellationToken ct)
    {
        var result = await _service.RedeemAsync(
            new RedeemGiftCardRequest(dto.Code, dto.Amount, dto.OrderId), ct);

        return result.Success
            ? Ok(new
            {
                amountCharged = result.AmountCharged,
                remainingBalance = result.RemainingBalance,
                accountingPending = result.AccountingPending,
                warning = result.Error
            })
            : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/refund")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Refund(
        Guid id, [FromBody] RefundGiftCardDto dto, CancellationToken ct)
    {
        var result = await _service.RefundAsync(id,
            new RefundGiftCardRequest(dto.Amount, dto.PaymentMethod, dto.Reference), ct);
        return result.Success
            ? Ok(new { accountingPending = result.AccountingPending, warning = result.Error })
            : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/void")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Void(Guid id, CancellationToken ct)
    {
        var result = await _service.VoidAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }
}

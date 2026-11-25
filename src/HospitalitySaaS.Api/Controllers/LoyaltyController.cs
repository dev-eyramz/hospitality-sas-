using HospitalitySaaS.Application.Loyalty;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateLoyaltyProgramDto(Guid VenueId, string Name, decimal PointsPerDollar, int PointsPerReward, decimal RewardAmount);
public record EnrollCustomerDto(Guid CustomerId);
public record EarnPointsDto(decimal OrderTotal, Guid? OrderId);
public record RedeemPointsDto();

[ApiController]
[Route("api/v1/loyalty")]
[RequireModuleEntitlement("crm_loyalty_giftcards")]
public class LoyaltyController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly LoyaltyService _service;

    public LoyaltyController(AppDbContext db, LoyaltyService service)
    {
        _db = db;
        _service = service;
    }

    [HttpGet("programs")]
    public async Task<IActionResult> ListPrograms([FromQuery] Guid venueId, CancellationToken ct)
    {
        var programs = await _db.LoyaltyPrograms.AsNoTracking()
            .Where(p => p.VenueId == venueId)
            .OrderByDescending(p => p.CreatedAt)
            .Select(p => new
            {
                p.Id, p.Name, p.IsActive, p.PointsPerDollar,
                p.PointsPerReward, p.RewardAmount, p.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(programs);
    }

    [HttpPost("programs")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateProgram([FromBody] CreateLoyaltyProgramDto dto, CancellationToken ct)
    {
        var result = await _service.CreateProgramAsync(
            new CreateLoyaltyProgramRequest(dto.VenueId, dto.Name, dto.PointsPerDollar, dto.PointsPerReward, dto.RewardAmount), ct);
        return result.Success ? Ok(new { id = result.Id }) : Conflict(new { error = result.Error });
    }

    [HttpGet("programs/{programId:guid}/accounts")]
    public async Task<IActionResult> ListAccounts(Guid programId, CancellationToken ct)
    {
        var accounts = await _db.LoyaltyAccounts.AsNoTracking()
            .Include(a => a.Customer)
            .Where(a => a.LoyaltyProgramId == programId)
            .Select(a => new
            {
                a.Id, a.CustomerId,
                CustomerName = a.Customer!.FirstName + " " + a.Customer.LastName,
                a.PointsBalance, a.LifetimePointsEarned, a.LifetimePointsRedeemed
            })
            .ToListAsync(ct);

        return Ok(accounts);
    }

    [HttpPost("programs/{programId:guid}/enroll")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Enroll(Guid programId, [FromBody] EnrollCustomerDto dto, CancellationToken ct)
    {
        var result = await _service.EnrollCustomerAsync(programId, dto.CustomerId, ct);
        return result.Success ? Ok(new { id = result.Id }) : Conflict(new { error = result.Error });
    }

    [HttpPost("accounts/{accountId:guid}/earn")]
    public async Task<IActionResult> Earn(Guid accountId, [FromBody] EarnPointsDto dto, CancellationToken ct)
    {
        var result = await _service.EarnPointsAsync(accountId, dto.OrderTotal, dto.OrderId, ct);
        return result.Success
            ? Ok(new { pointsEarned = result.PointsEarned, newBalance = result.NewBalance })
            : Conflict(new { error = result.Error });
    }

    [HttpPost("accounts/{accountId:guid}/redeem")]
    public async Task<IActionResult> Redeem(Guid accountId, CancellationToken ct)
    {
        var result = await _service.RedeemPointsAsync(accountId, ct);
        return result.Success
            ? Ok(new { pointsRedeemed = result.PointsRedeemed, newBalance = result.NewBalance, rewardAmount = result.RewardAmount })
            : Conflict(new { error = result.Error });
    }

    [HttpGet("accounts/{accountId:guid}/transactions")]
    public async Task<IActionResult> ListTransactions(Guid accountId, CancellationToken ct)
    {
        var transactions = await _db.LoyaltyTransactions.AsNoTracking()
            .Where(t => t.LoyaltyAccountId == accountId)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new
            {
                t.Id, Type = t.Type.ToString(), t.Points,
                t.ReferenceOrderId, t.Notes, t.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(transactions);
    }
}

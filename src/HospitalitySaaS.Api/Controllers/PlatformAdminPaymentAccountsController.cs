using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Platform admin endpoints for viewing all tenant payment accounts
/// and initiating internal transfers on behalf of tenants.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/payment-accounts")]
[Authorize(Policy = "PlatformAdminAccess")]
public class PlatformAdminPaymentAccountsController : ControllerBase
{
    private readonly TenantPaymentAccountsService _service;
    private readonly AppDbContext _db;

    public PlatformAdminPaymentAccountsController(TenantPaymentAccountsService service, AppDbContext db)
    {
        _service = service;
        _db = db;
    }

    /// <summary>
    /// Lists all tenant payment accounts with their balances.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ListAccounts([FromQuery] int limit = 100, CancellationToken ct = default)
    {
        var accounts = await _db.TenantPaymentAccounts
            .AsNoTracking()
            .OrderByDescending(a => a.CollectionBalance + a.PayoutBalance)
            .Take(limit)
            .Select(a => new
            {
                a.Id,
                a.TenantId,
                a.Provider,
                a.CollectionAccountId,
                a.CollectionBalance,
                a.CollectionCurrency,
                a.PayoutAccountId,
                a.PayoutBalance,
                a.PayoutCurrency,
                a.LastSyncedAt,
                a.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(accounts);
    }

    /// <summary>
    /// Gets a specific tenant's payment account.
    /// </summary>
    [HttpGet("{tenantId:guid}")]
    public async Task<IActionResult> GetAccount(Guid tenantId, CancellationToken ct)
    {
        var account = await _db.TenantPaymentAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

        if (account is null)
            return NotFound(new { message = "No payment account found for this tenant." });

        return Ok(new
        {
            account.Id,
            account.TenantId,
            account.Provider,
            account.CollectionAccountId,
            account.CollectionBalance,
            account.CollectionCurrency,
            account.PayoutAccountId,
            account.PayoutBalance,
            account.PayoutCurrency,
            account.LastSyncedAt,
            account.CreatedAt
        });
    }

    /// <summary>
    /// Syncs a specific tenant's account balances from the provider.
    /// </summary>
    [HttpPost("{tenantId:guid}/sync")]
    public async Task<IActionResult> SyncBalances(Guid tenantId, CancellationToken ct)
    {
        var account = await _service.SyncBalancesAsync(tenantId, ct);
        if (account is null)
            return BadRequest(new { message = "Provider does not support balance queries or returned no data." });
        return Ok(account);
    }

    /// <summary>
    /// Initiates an internal transfer on behalf of a tenant (Collection → Payout).
    /// Platform admins can do this to help tenants who need funds moved
    /// before they can process refunds/payouts.
    /// </summary>
    [HttpPost("{tenantId:guid}/transfer")]
    public async Task<IActionResult> InternalTransfer(Guid tenantId, [FromBody] TenantPaymentAccountsService.TransferRequest request, CancellationToken ct)
    {
        var result = await _service.InternalTransferAsync(tenantId, request, "platform", ct);
        if (!result.Success)
            return BadRequest(new { message = result.Error });
        return Ok(result.Transfer);
    }

    /// <summary>
    /// Lists transfer history for a specific tenant.
    /// </summary>
    [HttpGet("{tenantId:guid}/transfers")]
    public async Task<IActionResult> ListTransfers(Guid tenantId, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var transfers = await _service.ListTransfersAsync(tenantId, limit, ct);
        return Ok(transfers);
    }

    /// <summary>
    /// Lists all internal transfers across all tenants (for platform admin oversight).
    /// </summary>
    [HttpGet("transfers")]
    public async Task<IActionResult> ListAllTransfers([FromQuery] int limit = 100, CancellationToken ct = default)
    {
        var transfers = await _db.TenantAccountTransfers
            .AsNoTracking()
            .OrderByDescending(t => t.CreatedAt)
            .Take(limit)
            .Select(t => new
            {
                t.Id,
                t.TenantId,
                t.Amount,
                t.Currency,
                t.FromAccountType,
                t.ToAccountType,
                t.ProviderReference,
                t.Status,
                t.FailureReason,
                t.InitiatedBy,
                t.CreatedAt,
                t.CompletedAt
            })
            .ToListAsync(ct);

        return Ok(transfers);
    }
}

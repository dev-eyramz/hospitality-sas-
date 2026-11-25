using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Tenant-facing endpoints for managing payment accounts (Collection + Payout)
/// and internal transfers between them. Eganow uses two separate accounts:
///   - Collection Account: where incoming payments (Card + MOMO) land
///   - Payout Account: where outgoing payments (MOMO + Bank) are debited
/// Before a payout/refund can succeed, funds must be internally transferred
/// from Collection to Payout.
/// </summary>
[ApiController]
[Route("api/v1/payment-accounts")]
[Authorize]
[RequireModuleEntitlement("finance_accounting")]
public class TenantPaymentAccountsController : ControllerBase
{
    private readonly TenantPaymentAccountsService _service;
    private readonly ITenantContext _tenantContext;

    public TenantPaymentAccountsController(TenantPaymentAccountsService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");

    /// <summary>
    /// Gets the tenant's payment accounts (Collection + Payout) with
    /// current balances. Does not sync from provider — returns cached
    /// balances from the last sync.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetAccount(CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var account = await _service.GetAccountAsync(tenantId, ct);
        if (account is null)
            return Ok(new { configured = false, account = (object?)null, message = "No payment account configured. Sync balances first." });
        return Ok(new { configured = true, account, message = (string?)null });
    }

    /// <summary>
    /// Syncs the tenant's account balances from the provider and
    /// returns the updated account. Creates the account record if
    /// it doesn't exist yet.
    /// </summary>
    [HttpPost("sync")]
    public async Task<IActionResult> SyncBalances(CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var account = await _service.SyncBalancesAsync(tenantId, ct);
        if (account is null)
            return BadRequest(new { message = "Provider does not support balance queries or returned no data." });
        return Ok(account);
    }

    /// <summary>
    /// Transfers funds internally from Collection to Payout account.
    /// Required before payouts/refunds can succeed.
    /// </summary>
    [HttpPost("transfer")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> InternalTransfer([FromBody] TenantPaymentAccountsService.TransferRequest request, CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var result = await _service.InternalTransferAsync(tenantId, request, "tenant", ct);
        if (!result.Success)
            return BadRequest(new { message = result.Error });
        return Ok(result.Transfer);
    }

    /// <summary>
    /// Lists the tenant's transfer history (internal transfers between
    /// Collection and Payout accounts).
    /// </summary>
    [HttpGet("transfers")]
    public async Task<IActionResult> ListTransfers([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var tenantId = RequireTenantId();
        var transfers = await _service.ListTransfersAsync(tenantId, limit, ct);
        return Ok(transfers);
    }
}

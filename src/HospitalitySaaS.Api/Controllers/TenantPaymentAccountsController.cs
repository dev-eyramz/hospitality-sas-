using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Infrastructure.Tenancy;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Tenant-facing endpoints for managing payment accounts (Collection + Payout)
/// and internal transfers between them. Eganow uses two separate accounts:
///   - Collection Account: where incoming payments (Card + MOMO) land
///   - Payout Account: where outgoing payments (MOMO + Bank) are debited
/// Before an external payout can succeed, funds must be internally transferred
/// from Collection to Payout.
/// </summary>
[ApiController]
[Route("api/v1/payment-accounts")]
[Authorize]
[RequireModuleEntitlement("finance_accounting")]
public class TenantPaymentAccountsController : ControllerBase
{
    private readonly TenantPaymentAccountsService _service;
    private readonly PaymentAccountingService _accountingService;
    private readonly ITenantContext _tenantContext;

    public TenantPaymentAccountsController(
        TenantPaymentAccountsService service,
        PaymentAccountingService accountingService,
        ITenantContext tenantContext)
    {
        _service = service;
        _accountingService = accountingService;
        _tenantContext = tenantContext;
    }

    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");

    [HttpGet("accounting-mapping")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetAccountingMapping(CancellationToken ct)
        => Ok(await _accountingService.GetMappingAsync(ct));

    [HttpPut("accounting-mapping")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateAccountingMapping(
        [FromBody] UpdatePaymentAccountMappingRequest request,
        CancellationToken ct)
    {
        var result = await _accountingService.UpdateMappingAsync(request, ct);
        return result.Success ? Ok(result.Mapping) : BadRequest(new { error = result.Error });
    }

    [HttpGet("meal-booking-accounting-mapping")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetMealBookingAccountingMapping(CancellationToken ct)
        => Ok(await _accountingService.GetMealBookingMappingAsync(ct));

    [HttpPut("meal-booking-accounting-mapping")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateMealBookingAccountingMapping(
        [FromBody] UpdateMealBookingAccountingMappingRequest request,
        CancellationToken ct)
    {
        var result = await _accountingService.UpdateMealBookingMappingAsync(request, ct);
        return result.Success ? Ok(result.Mapping) : BadRequest(new { error = result.Error });
    }

    [HttpPost("accounting/reconcile")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ReconcileAccounting(CancellationToken ct)
        => Ok(await _accountingService.ReconcileCompletedTransactionsAsync(ct));

    /// <summary>
    /// Gets the tenant's payment accounts (Collection + Payout) with
    /// current balances. Does not sync from provider — returns cached
    /// balances from the last sync.
    /// </summary>
    [HttpGet]
    [Authorize(Roles = "Owner,Manager")]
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
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> SyncBalances(CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var account = await _service.SyncBalancesAsync(tenantId, ct);
        if (account is null)
            return BadRequest(new { message = "Provider does not support balance queries or returned no data." });
        return Ok(account);
    }

    [HttpGet("partners")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetPayoutPartners(CancellationToken ct)
    {
        var partners = await _service.GetPayoutPartnersAsync(RequireTenantId(), ct);
        return Ok(partners);
    }

    [HttpGet("collection-payout-partners")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetCollectionPayoutPartners(CancellationToken ct)
    {
        var partners = await _service.GetCollectionPayoutPartnersAsync(RequireTenantId(), ct);
        return Ok(partners);
    }

    [HttpPut("payout-destination")]
    [Authorize(Roles = "Owner,Manager")]
    public IActionResult UpdatePayoutDestination() =>
        StatusCode(StatusCodes.Status403Forbidden, new
        {
            error = "Platform Admin controls the default collection-settlement destination and mode."
        });

    [HttpGet("beneficiaries")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListBeneficiaries(CancellationToken ct)
        => Ok(await _service.ListBeneficiariesAsync(RequireTenantId(), ct));

    [HttpPost("beneficiaries")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateBeneficiary(
        [FromBody] TenantPaymentAccountsService.BeneficiaryRequest request,
        CancellationToken ct)
    {
        var result = await _service.CreateBeneficiaryAsync(RequireTenantId(), request, ct);
        return result.Success ? Ok(result.Beneficiary) : BadRequest(new { error = result.Error });
    }

    [HttpPut("beneficiaries/{beneficiaryId:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateBeneficiary(
        Guid beneficiaryId,
        [FromBody] TenantPaymentAccountsService.BeneficiaryRequest request,
        CancellationToken ct)
    {
        var result = await _service.UpdateBeneficiaryAsync(RequireTenantId(), beneficiaryId, request, ct);
        return result.Success ? Ok(result.Beneficiary) : BadRequest(new { error = result.Error, beneficiary = result.Beneficiary });
    }

    [HttpPut("beneficiaries/{beneficiaryId:guid}/active")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> SetBeneficiaryActive(
        Guid beneficiaryId, [FromBody] SetBeneficiaryActiveRequest request, CancellationToken ct)
    {
        var result = await _service.SetBeneficiaryActiveAsync(
            RequireTenantId(), beneficiaryId, request.IsActive, ct);
        return result.Success ? NoContent() : NotFound(new { error = result.Error });
    }

    [HttpGet("payouts")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListPayouts([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var payouts = await _service.ListPayoutsAsync(RequireTenantId(), limit, ct);
        return Ok(payouts);
    }

    [HttpGet("settlements")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListSettlements([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var settlements = await _service.ListSettlementsAsync(RequireTenantId(), limit, ct);
        return Ok(settlements);
    }

    [HttpPost("payouts")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> InitiatePayout(
        [FromBody] TenantPaymentAccountsService.PayoutRequest request,
        CancellationToken ct)
    {
        var initiatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "tenant";
        var result = await _service.InitiatePayoutAsync(RequireTenantId(), request, initiatedBy, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error, payout = result.Payout });
        return Ok(result.Payout);
    }

    [HttpPost("payouts/{payoutId:guid}/refresh")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RefreshPayout(Guid payoutId, CancellationToken ct)
    {
        var result = await _service.RefreshPayoutAsync(RequireTenantId(), payoutId, ct);
        if (!result.Success)
            return BadRequest(new { error = result.Error, payout = result.Payout });
        return Ok(result.Payout);
    }

    /// <summary>
    /// Transfers funds internally from Collection to Payout account.
    /// Required before external payouts can succeed.
    /// </summary>
    [HttpPost("transfer")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> InternalTransfer([FromBody] TenantPaymentAccountsService.TransferRequest request, CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var initiatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "tenant";
        var result = await _service.InternalTransferAsync(tenantId, request, initiatedBy, ct);
        if (!result.Success)
            return BadRequest(new { message = result.Error });
        return Ok(result.Transfer);
    }

    /// <summary>
    /// Lists the tenant's transfer history (internal transfers between
    /// Collection and Payout accounts).
    /// </summary>
    [HttpGet("transfers")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListTransfers([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var tenantId = RequireTenantId();
        var transfers = await _service.ListTransfersAsync(tenantId, limit, ct);
        return Ok(transfers);
    }

    public record SetBeneficiaryActiveRequest(bool IsActive);
}

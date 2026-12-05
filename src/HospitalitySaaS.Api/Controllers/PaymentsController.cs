using System.ComponentModel.DataAnnotations;
using System.Text;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record UpdatePaymentDto(decimal? Amount, string? Currency);
public record InitiatePaymentCollectionDto(
    [param: Required, StringLength(20)] string Channel,
    [param: StringLength(100)] string? PartnerCode,
    [param: StringLength(100)] string? AccountNumber,
    [param: StringLength(120)] string? AccountName,
    [param: EmailAddress, StringLength(160)] string? Email,
    [param: StringLength(160)] string? Narration,
    [param: Range(0, 12)] int ExpiryDateMonth,
    [param: Range(0, 99)] int ExpiryDateYear,
    [param: StringLength(4)] string? Cvv);
public record RecordManualOrderPaymentDto(
    Guid IdempotencyKey,
    [param: Range(typeof(decimal), "0.01", "9999999999")] decimal Amount,
    [param: Required, StringLength(20)] string PaymentMethod,
    [param: StringLength(120)] string? Reference,
    Guid? SplitId);
public record RecordManualRefundDto(
    [param: Required, StringLength(20)] string PaymentMethod,
    [param: Required, StringLength(120, MinimumLength = 1)] string Reference);

[ApiController]
[Route("api/v1/payments")]
[RequireModuleEntitlement("pos_orders")]
public class PaymentsController : ControllerBase
{
    private readonly PaymentService _service;
    private readonly AppDbContext _db;
    private readonly IPaymentGateway _defaultGateway;

    public PaymentsController(PaymentService service, AppDbContext db, IPaymentGateway defaultGateway)
    {
        _service = service;
        _db = db;
        _defaultGateway = defaultGateway;
    }

    // Payment records touch money — read access is management-only,
    // unlike e.g. order history which staff also need day-to-day.
    [HttpGet]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> List(
        [FromQuery] Guid? orderId, [FromQuery] PaymentRecordStatus? status,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _service.ListQuery(new PaymentListFilter(orderId, status, from, to));
        var result = await query
            .Select(p => new
            {
                p.Id, p.OrderId, p.OrderSplitId, p.Provider, p.ProviderPaymentIntentId,
                p.Amount, p.Currency, p.PaymentMethod, p.VerificationReference, Status = p.Status.ToString(),
                p.FailureReason, p.CreatedAt, p.SucceededAt, p.RefundedAt,
                p.RefundPaymentMethod, p.RefundReference, p.JournalEntryId, p.RefundJournalEntryId
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var p = await _service.GetAsync(id, ct);
        if (p is null)
            return NotFound();

        return Ok(new
        {
            p.Id, p.OrderId, p.OrderSplitId, p.Provider, p.ProviderPaymentIntentId,
            p.Amount, p.Currency, p.PaymentMethod, p.VerificationReference, Status = p.Status.ToString(),
            p.FailureReason, p.CreatedAt, p.SucceededAt, p.RefundedAt,
            p.RefundPaymentMethod, p.RefundReference, p.JournalEntryId, p.RefundJournalEntryId
        });
    }

    [HttpPost("{id:guid}/refresh")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RefreshStatus(Guid id, CancellationToken ct)
    {
        var result = await _service.RefreshPaymentStatusAsync(id, ct);
        if (!result.Success)
            return BadRequest(new { error = result.Error, status = result.Status });
        return Ok(result.Status);
    }

    [HttpGet("collection-options")]
    [Authorize]
    public async Task<IActionResult> CollectionOptions(CancellationToken ct)
    {
        var options = await _service.GetCollectionOptionsAsync(ct);
        return options is null
            ? BadRequest(new { error = "No tenant was resolved for this request." })
            : Ok(options);
    }

    /// <summary>
    /// splitId is optional — omit it to pay the whole order, pass a
    /// split's id to pay just that split (see
    /// PaymentService.InitiatePaymentAsync's doc comment and
    /// OrderSplitsController for how splits are created).
    /// </summary>
    [HttpPost("orders/{orderId:guid}/initiate")]
    [Authorize]
    public async Task<IActionResult> Initiate(
        Guid orderId, [FromQuery] Guid? splitId,
        [FromBody] InitiatePaymentCollectionDto? collection, CancellationToken ct)
    {
        var result = collection is null
            ? await _service.InitiatePaymentAsync(orderId, splitId, ct)
            : await _service.InitiatePaymentAsync(
                orderId,
                splitId,
                new PaymentCollectionDetails(
                    collection.PartnerCode ?? string.Empty,
                    collection.AccountNumber ?? string.Empty,
                    collection.AccountName,
                    collection.Email,
                    collection.Narration,
                    collection.ExpiryDateMonth,
                    collection.ExpiryDateYear,
                    collection.Cvv,
                    Channel: collection.Channel),
                customerAccountId: null,
                ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });

        return Ok(new { paymentId = result.PaymentId, clientSecret = result.ClientSecret, redirectHtml = result.RedirectHtml, status = result.Status });
    }

    [HttpPost("orders/{orderId:guid}/manual")]
    [Authorize]
    public async Task<IActionResult> RecordManualPayment(
        Guid orderId,
        [FromBody] RecordManualOrderPaymentDto request,
        CancellationToken ct)
    {
        var result = await _service.RecordManualOrderPaymentAsync(
            orderId,
            request.SplitId,
            request.IdempotencyKey,
            request.Amount,
            request.PaymentMethod,
            request.Reference,
            ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        if (result.AccountingPending)
            return Accepted(new { paymentId = result.PaymentId, accountingPending = true, error = result.Error });
        return Ok(new { paymentId = result.PaymentId, accountingPending = false });
    }

    /// <summary>
    /// DEPLOYMENT REQUIREMENT: this must be registered with Stripe as
    /// ONE global webhook URL on a host WITHOUT a tenant subdomain
    /// (e.g. https://api.yourapp.com/api/v1/payments/webhook, never
    /// https://acme.yourapp.com/...). Stripe calls this directly, with
    /// no knowledge of tenant subdomains and no JWT — tenant identity
    /// comes entirely from signature-verified PaymentIntent metadata.
    /// See PaymentService.HandleWebhookAsync's doc comment.
    ///
    /// [AllowAnonymous] is correct and necessary here — Stripe cannot
    /// send our bearer tokens. The signature check inside
    /// HandleWebhookAsync IS the authentication for this endpoint;
    /// don't "fix" this by trying to require a JWT.
    ///
    /// This is the platform-wide-gateway path only (Stripe, or
    /// UnconfiguredPaymentGateway in this environment) — the gateway is the
    /// one registered in DI (Program.cs), same as before pluggable
    /// per-tenant gateways existed. Tenants on a pluggable provider
    /// use the /webhook/{provider}/{tenantId} route below instead.
    /// </summary>
    [HttpPost("webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> Webhook(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var payload = await reader.ReadToEndAsync(ct);
        var signature = Request.Headers["Stripe-Signature"].ToString();

        var result = await _service.HandleWebhookAsync(_defaultGateway, payload, signature, ct);

        // Always 200 for a well-formed-but-irrelevant event (see
        // HandleWebhookAsync's "unrecognized event type" branch) so
        // Stripe doesn't retry-storm an endpoint that's working fine.
        // Only a genuine failure (bad signature, no matching payment
        // record) returns non-2xx, which DOES prompt a Stripe retry —
        // appropriate for those cases.
        return result.Success ? Ok() : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// Callback endpoint for pluggable per-tenant providers
    /// (Eganow/Hubtel/Paystack). Each tenant's config's WebhookUrl —
    /// what the platform admin registers with the provider on the
    /// tenant's behalf — should point here, with that tenant's own id
    /// and provider in the path. See
    /// PaymentService.HandlePluggableWebhookAsync's doc comment for why
    /// this can't share Stripe's single-endpoint design: there's no
    /// one shared secret across all tenants on a pluggable provider to
    /// verify against before knowing which tenant sent the callback.
    ///
    /// [AllowAnonymous] for the same reason as the Stripe webhook
    /// above — the provider can't send our bearer tokens. Provider
    /// specific signature/shared-secret verification inside
    /// HandlePluggableWebhookAsync's gateway call IS the authentication
    /// boundary here.
    /// </summary>
    [HttpPost("webhook/{provider}/{tenantId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> PluggableWebhook(string provider, Guid tenantId, CancellationToken ct)
    {
        if (!Enum.TryParse<PaymentGatewayProvider>(provider, true, out var parsedProvider))
            return NotFound();

        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var payload = await reader.ReadToEndAsync(ct);
        // Eganow's docs don't name a dedicated signature header for
        // callbacks (see EganowPaymentGateway.VerifyAndParseWebhook's
        // doc comment) — x-Auth doubles as the verification header for
        // that provider. Paystack's real header is x-paystack-signature.
        // Reading both here keeps this endpoint provider-agnostic; each
        // gateway's VerifyAndParseWebhook only looks at the value that
        // matters to it.
        var signature = Request.Headers.TryGetValue("x-paystack-signature", out var paystackSig)
            ? paystackSig.ToString()
            : Request.Headers["x-Auth"].ToString();

        var result = await _service.HandlePluggableWebhookAsync(tenantId, parsedProvider, payload, signature, ct);
        return result.Success ? Ok() : BadRequest(new { error = result.Error });
    }

    [HttpPost("orders/{orderId:guid}/refund")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Refund(Guid orderId, CancellationToken ct)
    {
        var result = await _service.RefundAsync(orderId, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return result.AccountingPending
            ? Accepted(new { accountingPending = true, warning = result.Error })
            : Ok(new { accountingPending = false });
    }

    /// <summary>
    /// Refunds a single split's payment, leaving sibling splits (and
    /// their own payment/refund state) untouched — see
    /// PaymentService.RefundSplitAsync's doc comment.
    /// </summary>
    [HttpPost("splits/{splitId:guid}/refund")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RefundSplit(Guid splitId, CancellationToken ct)
    {
        var result = await _service.RefundSplitAsync(splitId, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return result.AccountingPending
            ? Accepted(new { accountingPending = true, warning = result.Error })
            : Ok(new { accountingPending = false });
    }

    [HttpPost("{paymentId:guid}/refund-manual")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RecordManualRefund(
        Guid paymentId, [FromBody] RecordManualRefundDto request, CancellationToken ct)
    {
        var result = await _service.RecordManualRefundAsync(
            paymentId, request.PaymentMethod, request.Reference, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return result.AccountingPending
            ? Accepted(new { accountingPending = true, warning = result.Error })
            : Ok(new { accountingPending = false });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdatePaymentDto dto, CancellationToken ct)
    {
        var payment = await _db.Set<Payment>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (payment is null)
            return NotFound();

        if (payment.Status != PaymentRecordStatus.Pending)
            return Conflict(new { error = $"Cannot update payment in '{payment.Status}' status." });

        if (dto.Amount is not null)
            payment.Amount = dto.Amount.Value;
        if (dto.Currency is not null)
            payment.Currency = dto.Currency;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var payment = await _db.Set<Payment>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (payment is null)
            return NotFound();

        if (payment.Status == PaymentRecordStatus.Succeeded)
            return Conflict(new { error = "Cannot delete a succeeded payment. Use refund instead." });

        _db.Set<Payment>().Remove(payment);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}

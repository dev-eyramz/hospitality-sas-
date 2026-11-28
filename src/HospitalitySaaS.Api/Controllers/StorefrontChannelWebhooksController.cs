using HospitalitySaaS.Api.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/webhooks/storefront-channels")]
[AllowAnonymous]
public sealed class StorefrontChannelWebhooksController : ControllerBase
{
    private readonly StorefrontChannelWebhookService _service;

    public StorefrontChannelWebhooksController(StorefrontChannelWebhookService service)
    {
        _service = service;
    }

    [HttpPost("{connectionId:guid}/orders")]
    [RequestSizeLimit(256_000)]
    public async Task<IActionResult> ReceiveOrder(
        Guid connectionId,
        [FromHeader(Name = "X-Storefront-Webhook-Secret")] string? webhookSecret,
        [FromBody] StorefrontChannelOrderWebhook? order,
        CancellationToken ct)
    {
        var result = await _service.ReceiveOrderAsync(connectionId, webhookSecret, order, ct);
        if (result.Unauthorized)
            return Unauthorized(new { error = result.Error });
        if (!result.Accepted)
            return BadRequest(new { error = result.Error });
        return Accepted(new { receiptId = result.ReceiptId, status = result.Status });
    }
}

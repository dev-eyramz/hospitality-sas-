using System.Text.Json;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Tenancy;

namespace HospitalitySaaS.Api.Outbox;

public sealed class PaymentSettlementOutboxEventSender : IOutboxEventSender
{
    private readonly ITenantContext _tenantContext;
    private readonly TenantPaymentAccountsService _paymentAccounts;
    private readonly PlatformSubscriptionService _platformSubscriptions;

    public PaymentSettlementOutboxEventSender(
        ITenantContext tenantContext, TenantPaymentAccountsService paymentAccounts,
        PlatformSubscriptionService platformSubscriptions)
    {
        _tenantContext = tenantContext;
        _paymentAccounts = paymentAccounts;
        _platformSubscriptions = platformSubscriptions;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        var isTenantCollection = string.Equals(evt.EventType, "Payment.Succeeded", StringComparison.OrdinalIgnoreCase);
        var isPlatformCollection = string.Equals(evt.EventType, "PlatformSubscription.Payment.Succeeded", StringComparison.OrdinalIgnoreCase);
        if (!isTenantCollection && !isPlatformCollection)
            return;

        using var payload = JsonDocument.Parse(evt.Payload);
        if (_tenantContext is not TenantContext tenantContext)
            throw new InvalidOperationException("Tenant context implementation does not support background settlement scope.");
        tenantContext.Set(evt.TenantId, "payment-settlement");

        if (isTenantCollection)
        {
            var hasPaymentId = payload.RootElement.TryGetProperty("Id", out var paymentIdValue)
                || payload.RootElement.TryGetProperty("id", out paymentIdValue);
            if (!hasPaymentId || !paymentIdValue.TryGetGuid(out var paymentId))
                throw new JsonException("Payment.Succeeded event did not contain a valid payment id.");
            await _paymentAccounts.SettleCollectedPaymentAsync(evt.TenantId, paymentId, ct);
            return;
        }

        var hasInvoiceId = payload.RootElement.TryGetProperty("invoiceId", out var invoiceIdValue)
            || payload.RootElement.TryGetProperty("InvoiceId", out invoiceIdValue);
        if (!hasInvoiceId || !invoiceIdValue.TryGetGuid(out var invoiceId))
            throw new JsonException("Platform subscription success event did not contain a valid invoice id.");
        await _platformSubscriptions.ProcessAutomaticPlatformSettlementAsync(invoiceId, ct);
    }
}

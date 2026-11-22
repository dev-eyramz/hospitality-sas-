using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// Background service that polls every 21 seconds for pending payment
/// transactions older than 15 minutes. For each expired pending payment,
/// it queries the payment provider for the current status and either:
///   - Marks it Succeeded (if the provider says it completed)
///   - Marks it Failed (if the provider says it failed)
///   - Marks it Failed/Expired (if it's still pending after 15 min)
///
/// This handles the case where a webhook callback was missed or delayed
/// — without this poller, a payment could stay "Pending" forever if the
/// webhook never arrives.
///
/// Also checks platform subscription invoices (pending invoices older
/// than 15 min) and marks them as failed if the payment hasn't been
/// confirmed.
///
/// TENANT-SCOPING: This runs as a background service outside any HTTP
/// request, so ITenantContext is never populated. It uses AppDbContext
/// via IServiceScopeFactory (scoped per iteration), and explicitly sets
/// tenant context for each payment it processes — same pattern as
/// OutboxDispatcherService but with per-tenant scope for the gateway
/// factory resolution.
/// </summary>
public class PaymentStatusPoller : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PaymentStatusPoller> _logger;

    /// <summary>
    /// How often to poll for stuck pending payments.
    /// </summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(21);

    /// <summary>
    /// Payments pending longer than this are considered expired and
    /// will be failed if the provider can't confirm they succeeded.
    /// </summary>
    private static readonly TimeSpan PaymentExpiryWindow = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Max payments to check per poll cycle — prevents a single cycle
    /// from running too long if there's a large backlog.
    /// </summary>
    private const int BatchSize = 25;

    public PaymentStatusPoller(IServiceScopeFactory scopeFactory, ILogger<PaymentStatusPoller> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("PaymentStatusPoller started. Polling every {Interval}s, expiry window {Expiry}min.",
            PollInterval.TotalSeconds, PaymentExpiryWindow.TotalMinutes);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollAndExpireAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "PaymentStatusPoller cycle failed");
            }

            await Task.Delay(PollInterval, stoppingToken);
        }
    }

    private async Task PollAndExpireAsync(CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow - PaymentExpiryWindow;

        // ── 1. Tenant payments (Payment table) ─────────────────────
        await ExpireTenantPaymentsAsync(cutoff, ct);

        // ── 2. Platform subscription invoices ──────────────────────
        await ExpireSubscriptionInvoicesAsync(cutoff, ct);
    }

    /// <summary>
    /// Checks ALL pending tenant payments with the provider every 21
    /// seconds. If the provider confirms success/failure, we resolve
    /// immediately. Only if the provider still says "pending" AND the
    /// payment is older than 15 minutes do we expire it.
    /// </summary>
    private async Task ExpireTenantPaymentsAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Check ALL pending payments — not just old ones. The 15-min
        // threshold only determines whether to expire; a payment that
        // just went through might already be confirmed at the provider
        // before the webhook arrives.
        var pendingPayments = await db.Set<Payment>()
            .Where(p => p.Status == PaymentRecordStatus.Pending)
            .OrderBy(p => p.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (pendingPayments.Count == 0)
            return;

        _logger.LogDebug("Checking {Count} pending payments with providers", pendingPayments.Count);

        var gatewayFactory = scope.ServiceProvider.GetRequiredService<IPaymentGatewayFactory>();

        foreach (var payment in pendingPayments)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                // Need the provider payment intent ID to check status
                if (string.IsNullOrEmpty(payment.ProviderPaymentIntentId))
                {
                    payment.Status = PaymentRecordStatus.Failed;
                    payment.FailureReason = "Expired: no provider reference";
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                // Get the gateway for this tenant to check status
                var gateway = await gatewayFactory.GetGatewayAsync(payment.TenantId, ct);
                var result = await gateway.CheckTransactionStatusAsync(payment.ProviderPaymentIntentId, ct);

                if (result is null)
                {
                    // Provider couldn't determine status.
                    // Only expire if past the 15-min window.
                    if (payment.CreatedAt < cutoff)
                    {
                        payment.Status = PaymentRecordStatus.Failed;
                        payment.FailureReason = "Expired: payment not confirmed within 15 minutes";
                        _logger.LogWarning("Payment {PaymentId} expired — provider returned null status", payment.Id);
                    }
                    // else: still young, leave pending for next cycle
                }
                else
                {
                    switch (result.Status)
                    {
                        case PaymentCheckStatus.Succeeded:
                            payment.Status = PaymentRecordStatus.Succeeded;
                            payment.SucceededAt = DateTimeOffset.UtcNow;

                            // Update order payment status
                            var order = await db.Set<Order>().FirstOrDefaultAsync(o => o.Id == payment.OrderId, ct);
                            if (order is not null)
                                order.PaymentStatus = PaymentStatus.Paid;

                            _logger.LogInformation("Payment {PaymentId} resolved as Succeeded via status check", payment.Id);
                            break;

                        case PaymentCheckStatus.Failed:
                            payment.Status = PaymentRecordStatus.Failed;
                            payment.FailureReason = result.FailureReason ?? "Payment failed (confirmed via status check)";
                            _logger.LogInformation("Payment {PaymentId} resolved as Failed via status check", payment.Id);
                            break;

                        case PaymentCheckStatus.Pending:
                            // Provider says still pending — only expire if past 15 min
                            if (payment.CreatedAt < cutoff)
                            {
                                payment.Status = PaymentRecordStatus.Failed;
                                payment.FailureReason = "Expired: payment still pending after 15 minutes";
                                _logger.LogWarning("Payment {PaymentId} expired — still pending at provider after 15min", payment.Id);
                            }
                            // else: still young, leave pending for next cycle
                            break;
                    }
                }

                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Failed to check/expire payment {PaymentId}", payment.Id);
                // Don't break the loop — continue with the next payment
            }
        }
    }

    /// <summary>
    /// Finds pending platform subscription invoices older than 15 minutes
    /// and marks them as failed. Also marks the associated subscription
    /// as past_due if it's still pending.
    /// </summary>
    private async Task ExpireSubscriptionInvoicesAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var staleInvoices = await db.PlatformSubscriptionInvoices
            .Where(i => i.Status == "pending" && i.CreatedAt < cutoff)
            .OrderBy(i => i.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (staleInvoices.Count == 0)
            return;

        _logger.LogDebug("Found {Count} stale pending subscription invoices (older than 15min)", staleInvoices.Count);

        foreach (var invoice in staleInvoices)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                invoice.Status = "failed";
                invoice.FailureReason = "Payment not confirmed within 15 minutes";
                invoice.UpdatedAt = DateTimeOffset.UtcNow;

                // Mark the subscription as past_due if it's still pending
                var subscription = await db.TenantSubscriptions
                    .FirstOrDefaultAsync(s => s.Id == invoice.SubscriptionId, ct);
                if (subscription is not null && subscription.Status == "pending")
                {
                    subscription.Status = "past_due";
                    subscription.UpdatedAt = DateTimeOffset.UtcNow;
                }

                await db.SaveChangesAsync(ct);
                _logger.LogWarning("Subscription invoice {InvoiceId} expired — payment not confirmed within 15min", invoice.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Failed to expire subscription invoice {InvoiceId}", invoice.Id);
            }
        }
    }
}

using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// Reconciles pending collection and payout transactions every 25 seconds.
/// Each tenant is processed through the normal app_user connection with
/// tenant context set from the database, preserving query filters and RLS.
/// </summary>
public class PaymentStatusPoller : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PaymentStatusPoller> _logger;
    private Guid? _lastTenantId;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan PaymentExpiryWindow = TimeSpan.FromMinutes(15);
    private const int BatchSize = 25;
    private const int PlatformInvoiceBatchSize = 5;
    private const int PlatformPayoutBatchSize = 5;

    public PaymentStatusPoller(IServiceScopeFactory scopeFactory, ILogger<PaymentStatusPoller> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("PaymentStatusPoller started. Polling every {Interval}s.", PollInterval.TotalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcilePendingTransactionsAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Payment status reconciliation cycle failed.");
            }

            await Task.Delay(PollInterval, stoppingToken);
        }
    }

    private async Task ReconcilePendingTransactionsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var tenantContext = services.GetRequiredService<ITenantContext>() as TenantContext
            ?? throw new InvalidOperationException("Payment reconciliation requires the standard tenant context.");
        var paymentService = services.GetRequiredService<PaymentService>();
        var paymentAccountsService = services.GetRequiredService<TenantPaymentAccountsService>();
        var platformSubscriptionService = services.GetRequiredService<PlatformSubscriptionService>();
        var remaining = BatchSize;

        var pendingInvoices = await db.PlatformSubscriptionInvoices.AsNoTracking()
            .Where(invoice => invoice.Status == "pending")
            .OrderBy(invoice => invoice.CreatedAt)
            .Select(invoice => invoice.Id)
            .Take(Math.Min(PlatformInvoiceBatchSize, remaining))
            .ToListAsync(ct);
        foreach (var invoiceId in pendingInvoices)
        {
            await RunStatusCheckAsync(
                "platform subscription invoice",
                invoiceId,
                () => platformSubscriptionService.RefreshInvoiceStatusAsync(invoiceId, ct));
            remaining--;
        }

        var pendingPlatformPayouts = await db.Set<PlatformPaymentPayout>().AsNoTracking()
            .Where(payout => payout.Status == "pending")
            .OrderBy(payout => payout.CreatedAt)
            .Select(payout => payout.Id)
            .Take(Math.Min(PlatformPayoutBatchSize, remaining))
            .ToListAsync(ct);
        foreach (var payoutId in pendingPlatformPayouts)
        {
            await RunStatusCheckAsync(
                "platform payout",
                payoutId,
                () => platformSubscriptionService.RefreshPlatformPayoutAsync(payoutId, ct));
            remaining--;
        }

        if (remaining <= 0)
            return;

        var tenantIds = await db.Tenants.AsNoTracking()
            .OrderBy(tenant => tenant.Id)
            .Select(tenant => tenant.Id)
            .ToListAsync(ct);
        if (tenantIds.Count == 0)
            return;

        var startIndex = _lastTenantId is Guid lastTenantId
            ? tenantIds.FindIndex(tenantId => tenantId.CompareTo(lastTenantId) > 0)
            : 0;
        if (startIndex < 0)
            startIndex = 0;

        for (var offset = 0; offset < tenantIds.Count && remaining > 0; offset++)
        {
            var tenantId = tenantIds[(startIndex + offset) % tenantIds.Count];
            tenantContext.Set(tenantId, "payment-status-poller");
            db.ChangeTracker.Clear();
            _lastTenantId = tenantId;

            var paymentIds = await db.Payments.AsNoTracking()
                .Where(payment => payment.Status == PaymentRecordStatus.Pending)
                .OrderBy(payment => payment.CreatedAt)
                .Select(payment => new { payment.Id, payment.CreatedAt })
                .Take(1)
                .ToListAsync(ct);
            if (paymentIds.Count > 0 && remaining > 0)
            {
                var payment = paymentIds[0];
                var result = await paymentService.RefreshPaymentStatusAsync(payment.Id, ct);
                if (!result.Success)
                    _logger.LogWarning("Could not reconcile tenant payment {PaymentId}: {Error}", payment.Id, result.Error);
                else if (result.Status?.Status == nameof(PaymentRecordStatus.Pending)
                    && payment.CreatedAt < DateTimeOffset.UtcNow - PaymentExpiryWindow)
                {
                    var expired = await paymentService.FailExpiredPaymentAsync(
                        payment.Id,
                        "Payment remained pending after 15 minutes and was expired during status reconciliation.",
                        ct);
                    if (!expired.Success)
                        _logger.LogWarning("Could not expire tenant payment {PaymentId}: {Error}", payment.Id, expired.Error);
                }
                remaining--;
            }

            if (remaining <= 0)
                break;

            db.ChangeTracker.Clear();
            var payoutIds = await db.Set<TenantPaymentPayout>().AsNoTracking()
                .Where(payout => payout.Status == "pending")
                .OrderBy(payout => payout.CreatedAt)
                .Select(payout => payout.Id)
                .Take(1)
                .ToListAsync(ct);
            if (payoutIds.Count > 0)
            {
                var payoutResult = await paymentAccountsService.RefreshPayoutAsync(tenantId, payoutIds[0], ct);
                if (!payoutResult.Success)
                    _logger.LogWarning("Could not reconcile tenant payout {PayoutId}: {Error}", payoutIds[0], payoutResult.Error);
                remaining--;
            }
        }
    }

    private async Task RunStatusCheckAsync<T>(
        string transactionType,
        Guid transactionId,
        Func<Task<(bool Success, string? Error, T Result)>> statusCheck)
    {
        try
        {
            var result = await statusCheck();
            if (!result.Success)
                _logger.LogWarning("Could not reconcile {TransactionType} {TransactionId}: {Error}",
                    transactionType, transactionId, result.Error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not reconcile {TransactionType} {TransactionId}.", transactionType, transactionId);
        }
    }
}

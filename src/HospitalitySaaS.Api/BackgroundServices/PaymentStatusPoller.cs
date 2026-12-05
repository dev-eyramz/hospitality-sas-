using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Api.BackgroundServices;

/// <summary>
/// Reconciles pending transactions and schedules opted-in subscription
/// renewals every 25 seconds, timing out unresolved transactions after ten minutes.
/// Each tenant is processed through the normal app_user connection with
/// tenant context set from the database, preserving query filters and RLS.
/// </summary>
public class PaymentStatusPoller : BackgroundService
{
    private const string UnrecognizedPayoutStatusFailureReason = "Eganow returned an unrecognized payout status.";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PaymentStatusPoller> _logger;
    private readonly Dictionary<Guid, int> _tenantPaymentOffsets = new();
    private readonly Dictionary<Guid, int> _tenantBookingPaymentOffsets = new();
    private readonly Dictionary<Guid, int> _tenantPayoutOffsets = new();
    private Guid? _lastTenantId;
    private int _platformInvoiceOffset;
    private int _platformPayoutOffset;
    private int _subscriptionRenewalOffset;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(25);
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
        var bookingPaymentService = services.GetRequiredService<BookingPaymentService>();
        var paymentAccountsService = services.GetRequiredService<TenantPaymentAccountsService>();
        var platformSubscriptionService = services.GetRequiredService<PlatformSubscriptionService>();
        var remaining = BatchSize;

        var pendingInvoiceQuery = db.PlatformSubscriptionInvoices.AsNoTracking()
            .Where(invoice => invoice.Status == "pending" && invoice.GatewayConfigId == null);
        var pendingInvoiceCount = await pendingInvoiceQuery.CountAsync(ct);
        var invoiceOffset = pendingInvoiceCount == 0 ? 0 : _platformInvoiceOffset % pendingInvoiceCount;
        List<Guid> pendingInvoices = [];
        if (pendingInvoiceCount > 0)
        {
            pendingInvoices = await pendingInvoiceQuery
                .OrderBy(invoice => invoice.CreatedAt)
                .ThenBy(invoice => invoice.Id)
                .Skip(invoiceOffset)
                .Take(Math.Min(Math.Min(PlatformInvoiceBatchSize, remaining), pendingInvoiceCount - invoiceOffset))
                .Select(invoice => invoice.Id)
                .ToListAsync(ct);
        }
        if (pendingInvoiceCount > 0 && pendingInvoices.Count > 0)
            _platformInvoiceOffset = (invoiceOffset + pendingInvoices.Count) % pendingInvoiceCount;
        foreach (var invoiceId in pendingInvoices)
        {
            await RunStatusCheckAsync(
                "platform subscription invoice",
                invoiceId,
                () => platformSubscriptionService.RefreshInvoiceStatusAsync(invoiceId, ct));
            remaining--;
        }

        if (remaining > 0)
        {
            var dueFreePlanChanges = await db.TenantSubscriptions.AsNoTracking()
                .Where(subscription => subscription.Status == "active"
                    && subscription.PendingPlanId != null
                    && subscription.PendingPlan != null
                    && subscription.PendingPlan.PlanType == "free"
                    && subscription.CurrentPeriodEnd <= DateTimeOffset.UtcNow)
                .OrderBy(subscription => subscription.CurrentPeriodEnd)
                .ThenBy(subscription => subscription.Id)
                .Take(Math.Min(5, remaining))
                .Select(subscription => new { subscription.Id, subscription.TenantId })
                .ToListAsync(ct);

            foreach (var subscription in dueFreePlanChanges)
            {
                tenantContext.Set(subscription.TenantId, "subscription-plan-change-poller");
                db.ChangeTracker.Clear();
                await RunStatusCheckAsync(
                    "free subscription plan change",
                    subscription.Id,
                    async () =>
                    {
                        var result = await platformSubscriptionService.ApplyDueFreePlanChangeAsync(subscription.Id, ct);
                        return (result.Success, result.Error, result.Error);
                    });
                remaining--;
            }
        }

        if (remaining > 0)
        {
            var dueCancellations = await db.TenantSubscriptions.AsNoTracking()
                .Where(subscription => (subscription.Status == "active" || subscription.Status == "trialing")
                    && subscription.CurrentPeriodEnd <= DateTimeOffset.UtcNow
                    && (subscription.CancelAtPeriodEnd || subscription.Status == "trialing")
                    && subscription.PendingPlanId == null)
                .OrderBy(subscription => subscription.CurrentPeriodEnd)
                .ThenBy(subscription => subscription.Id)
                .Take(Math.Min(5, remaining))
                .Select(subscription => new { subscription.Id, subscription.TenantId })
                .ToListAsync(ct);

            foreach (var subscription in dueCancellations)
            {
                tenantContext.Set(subscription.TenantId, "subscription-cancellation-poller");
                db.ChangeTracker.Clear();
                await RunStatusCheckAsync(
                    "subscription cancellation",
                    subscription.Id,
                    async () =>
                    {
                        var result = await platformSubscriptionService.ExpireDueCancellationAsync(subscription.Id, ct);
                        return (result.Success, result.Error, result.Error);
                    });
                remaining--;
            }
        }

        if (remaining > 0)
        {
            var dueSubscriptionQuery = db.TenantSubscriptions.AsNoTracking()
                .Where(subscription => subscription.AutoRenew
                    && subscription.TenantPaymentMethod == "mobile_money"
                    && subscription.Status == "active"
                    && (!subscription.CancelAtPeriodEnd || subscription.PendingPlanId != null)
                    && (subscription.PendingPlan == null || subscription.PendingPlan.PlanType != "free")
                    && subscription.NextPaymentAttempt <= DateTimeOffset.UtcNow);
            var dueSubscriptionCount = await dueSubscriptionQuery.CountAsync(ct);
            var renewalOffset = dueSubscriptionCount == 0 ? 0 : _subscriptionRenewalOffset % dueSubscriptionCount;
            var dueSubscriptions = await dueSubscriptionQuery
                .OrderBy(subscription => subscription.NextPaymentAttempt)
                .ThenBy(subscription => subscription.Id)
                .Skip(renewalOffset)
                .Take(Math.Min(Math.Min(5, remaining), dueSubscriptionCount - renewalOffset))
                .Select(subscription => new { subscription.Id, subscription.TenantId })
                .ToListAsync(ct);
            if (dueSubscriptionCount > 0 && dueSubscriptions.Count > 0)
                _subscriptionRenewalOffset = (renewalOffset + dueSubscriptions.Count) % dueSubscriptionCount;

            foreach (var subscription in dueSubscriptions)
            {
                tenantContext.Set(subscription.TenantId, "subscription-renewal-poller");
                db.ChangeTracker.Clear();
                await RunStatusCheckAsync(
                    "automatic subscription renewal",
                    subscription.Id,
                    async () =>
                    {
                        var result = await platformSubscriptionService.ProcessRenewalAsync(subscription.Id, ct);
                        return (result.Success, result.Error, result.Pending);
                    });
                remaining--;
            }
        }

        var pendingPlatformPayoutQuery = db.Set<PlatformPaymentPayout>().AsNoTracking()
            .Where(payout => payout.Status == "pending"
                || payout.Status == "failed" && payout.FailureReason == UnrecognizedPayoutStatusFailureReason);
        var pendingPlatformPayoutCount = await pendingPlatformPayoutQuery.CountAsync(ct);
        var platformPayoutOffset = pendingPlatformPayoutCount == 0 ? 0 : _platformPayoutOffset % pendingPlatformPayoutCount;
        List<Guid> pendingPlatformPayouts = [];
        if (pendingPlatformPayoutCount > 0)
        {
            pendingPlatformPayouts = await pendingPlatformPayoutQuery
                .OrderBy(payout => payout.CreatedAt)
                .ThenBy(payout => payout.Id)
                .Skip(platformPayoutOffset)
                .Take(Math.Min(Math.Min(PlatformPayoutBatchSize, remaining), pendingPlatformPayoutCount - platformPayoutOffset))
                .Select(payout => payout.Id)
                .ToListAsync(ct);
        }
        if (pendingPlatformPayoutCount > 0 && pendingPlatformPayouts.Count > 0)
            _platformPayoutOffset = (platformPayoutOffset + pendingPlatformPayouts.Count) % pendingPlatformPayoutCount;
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

        db.ChangeTracker.Clear();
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

            var pendingBookingAttemptQuery = db.BookingPaymentAttempts.AsNoTracking()
                .Where(attempt => attempt.Status == BookingPaymentAttemptStatus.Pending);
            var pendingBookingAttemptCount = await pendingBookingAttemptQuery.CountAsync(ct);
            if (pendingBookingAttemptCount > 0)
            {
                var bookingPaymentOffset = _tenantBookingPaymentOffsets.GetValueOrDefault(tenantId)
                    % pendingBookingAttemptCount;
                var bookingAttemptId = await pendingBookingAttemptQuery
                    .OrderBy(attempt => attempt.CreatedAt)
                    .ThenBy(attempt => attempt.Id)
                    .Skip(bookingPaymentOffset)
                    .Select(attempt => (Guid?)attempt.Id)
                    .FirstOrDefaultAsync(ct);
                if (bookingAttemptId is Guid pendingBookingAttemptId)
                {
                    _tenantBookingPaymentOffsets[tenantId] = (bookingPaymentOffset + 1) % pendingBookingAttemptCount;
                    var bookingResult = await bookingPaymentService.RefreshPaymentAttemptStatusAsync(
                        pendingBookingAttemptId, ct);
                    if (!bookingResult.Success)
                        _logger.LogWarning("Could not reconcile booking payment attempt {AttemptId}: {Error}",
                            pendingBookingAttemptId, bookingResult.Error);
                    remaining--;
                }
            }

            if (remaining <= 0)
                break;

            db.ChangeTracker.Clear();
            var pendingPaymentQuery = db.Payments.AsNoTracking()
                .Where(payment => payment.Status == PaymentRecordStatus.Pending);
            var pendingPaymentCount = await pendingPaymentQuery.CountAsync(ct);
            if (pendingPaymentCount > 0)
            {
                var paymentOffset = _tenantPaymentOffsets.GetValueOrDefault(tenantId) % pendingPaymentCount;
                var payment = await pendingPaymentQuery
                    .OrderBy(payment => payment.CreatedAt)
                    .ThenBy(payment => payment.Id)
                    .Skip(paymentOffset)
                    .Select(payment => new { payment.Id, payment.CreatedAt })
                    .FirstOrDefaultAsync(ct);
                if (payment is not null)
                {
                    _tenantPaymentOffsets[tenantId] = (paymentOffset + 1) % pendingPaymentCount;
                    var result = await paymentService.RefreshPaymentStatusAsync(payment.Id, ct);
                    if (!result.Success)
                        _logger.LogWarning("Could not reconcile tenant payment {PaymentId}: {Error}", payment.Id, result.Error);
                    else if (PaymentReconciliationPolicy.HasTimedOut(payment.CreatedAt, DateTimeOffset.UtcNow)
                        && (!result.Success || result.Status?.Status == nameof(PaymentRecordStatus.Pending)))
                    {
                        var expired = await paymentService.FailExpiredPaymentAsync(
                            payment.Id,
                            PaymentReconciliationPolicy.TimedOutFailureReason,
                            ct);
                        if (!expired.Success)
                            _logger.LogWarning("Could not expire tenant payment {PaymentId}: {Error}", payment.Id, expired.Error);
                    }
                    remaining--;
                }
            }

            if (remaining <= 0)
                break;

            db.ChangeTracker.Clear();
            var pendingPayoutQuery = db.Set<TenantPaymentPayout>().AsNoTracking()
                .Where(payout => payout.Status == "pending");
            var pendingPayoutCount = await pendingPayoutQuery.CountAsync(ct);
            if (pendingPayoutCount > 0)
            {
                var payoutOffset = _tenantPayoutOffsets.GetValueOrDefault(tenantId) % pendingPayoutCount;
                var payoutId = await pendingPayoutQuery
                    .OrderBy(payout => payout.CreatedAt)
                    .ThenBy(payout => payout.Id)
                    .Skip(payoutOffset)
                    .Select(payout => (Guid?)payout.Id)
                    .FirstOrDefaultAsync(ct);
                if (payoutId is Guid pendingPayoutId)
                {
                    _tenantPayoutOffsets[tenantId] = (payoutOffset + 1) % pendingPayoutCount;
                    var payoutResult = await paymentAccountsService.RefreshPayoutAsync(tenantId, pendingPayoutId, ct);
                    if (!payoutResult.Success)
                        _logger.LogWarning("Could not reconcile tenant payout {PayoutId}: {Error}", pendingPayoutId, payoutResult.Error);
                    remaining--;
                }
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

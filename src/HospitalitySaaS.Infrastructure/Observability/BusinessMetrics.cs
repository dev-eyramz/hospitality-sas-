using System.Diagnostics.Metrics;

namespace HospitalitySaaS.Infrastructure.Observability;

/// <summary>
/// Custom business metrics, distinct from the generic HTTP
/// request-count/duration metrics OpenTelemetry's ASP.NET Core
/// instrumentation already provides automatically. Those tell you
/// "the API is responding"; these tell you "the restaurant is
/// actually running" — order throughput, payment failure rate,
/// kitchen ticket age, low-stock frequency. The difference matters:
/// a system can have perfect HTTP metrics while every payment is
/// silently failing, and generic instrumentation would never surface
/// that.
///
/// Registered as a Singleton (Program.cs) — a Meter and its
/// instruments are meant to be long-lived for the process lifetime,
/// not created per-request.
///
/// Every instrument is tagged with tenant_id where the call site has
/// one available, so a Prometheus/Grafana dashboard can break these
/// down per tenant, not just in aggregate — important in a
/// multi-tenant system where one noisy or struggling tenant
/// shouldn't be invisible inside a global average.
/// </summary>
public class BusinessMetrics
{
    public const string MeterName = "HospitalitySaaS.Business";

    private readonly Counter<long> _ordersPlaced;
    private readonly Counter<long> _orderPlacementFailures;
    private readonly Counter<long> _paymentsSucceeded;
    private readonly Counter<long> _paymentsFailed;
    private readonly Counter<long> _lowStockEvents;
    private readonly Histogram<double> _kitchenTicketCompletionMinutes;
    private readonly Counter<long> _shiftSchedulingRejections;

    // Constructs its own Meter directly rather than taking IMeterFactory
    // via DI — that abstraction lives in a package whose availability
    // to a plain class-library project (Infrastructure uses
    // Microsoft.NET.Sdk, not Microsoft.NET.Sdk.Web) wasn't something
    // to assume without the ability to verify it here (no network
    // access to check NuGet, no SDK to compile-check). `Meter` itself
    // is unambiguously part of System.Diagnostics.DiagnosticSource,
    // in the base class library — no package uncertainty, and for a
    // single app-wide Meter instance the factory abstraction's main
    // benefit (multiple/scoped Meter instances) isn't needed anyway.
    private readonly Meter _meter;

    public BusinessMetrics()
    {
        _meter = new Meter(MeterName);

        _ordersPlaced = _meter.CreateCounter<long>(
            "orders.placed", unit: "{order}", description: "Orders successfully placed, by venue and fulfillment type.");
        _orderPlacementFailures = _meter.CreateCounter<long>(
            "orders.placement_failures", unit: "{order}", description: "Order placement attempts that failed (insufficient stock, invalid items, etc).");
        _paymentsSucceeded = _meter.CreateCounter<long>(
            "payments.succeeded", unit: "{payment}", description: "Payments confirmed successful via gateway webhook.");
        _paymentsFailed = _meter.CreateCounter<long>(
            "payments.failed", unit: "{payment}", description: "Payments that failed at the gateway.");
        _lowStockEvents = _meter.CreateCounter<long>(
            "inventory.low_stock_events", unit: "{event}", description: "Times an inventory item crossed its reorder threshold.");
        _kitchenTicketCompletionMinutes = _meter.CreateHistogram<double>(
            "kitchen.ticket_completion_minutes", unit: "min", description: "Time from a kitchen ticket firing to reaching Ready.");
        _shiftSchedulingRejections = _meter.CreateCounter<long>(
            "scheduling.rejections", unit: "{attempt}", description: "Shift assignment/swap attempts rejected by ShiftSchedulingRules, tagged by reason category.");
    }

    public void OrderPlaced(Guid tenantId, Guid venueId, string fulfillmentType) =>
        _ordersPlaced.Add(1, new KeyValuePair<string, object?>("tenant_id", tenantId.ToString()),
            new KeyValuePair<string, object?>("venue_id", venueId.ToString()),
            new KeyValuePair<string, object?>("fulfillment_type", fulfillmentType));

    public void OrderPlacementFailed(Guid tenantId, string reasonCategory) =>
        _orderPlacementFailures.Add(1, new KeyValuePair<string, object?>("tenant_id", tenantId.ToString()),
            new KeyValuePair<string, object?>("reason", reasonCategory));

    public void PaymentSucceeded(Guid tenantId) =>
        _paymentsSucceeded.Add(1, new KeyValuePair<string, object?>("tenant_id", tenantId.ToString()));

    public void PaymentFailed(Guid tenantId) =>
        _paymentsFailed.Add(1, new KeyValuePair<string, object?>("tenant_id", tenantId.ToString()));

    public void LowStockEvent(Guid tenantId, Guid venueId) =>
        _lowStockEvents.Add(1, new KeyValuePair<string, object?>("tenant_id", tenantId.ToString()),
            new KeyValuePair<string, object?>("venue_id", venueId.ToString()));

    public void KitchenTicketCompleted(Guid tenantId, TimeSpan duration) =>
        _kitchenTicketCompletionMinutes.Record(duration.TotalMinutes, new KeyValuePair<string, object?>("tenant_id", tenantId.ToString()));

    public void SchedulingRejected(Guid tenantId, string reasonCategory) =>
        _shiftSchedulingRejections.Add(1, new KeyValuePair<string, object?>("tenant_id", tenantId.ToString()),
            new KeyValuePair<string, object?>("reason", reasonCategory));
}

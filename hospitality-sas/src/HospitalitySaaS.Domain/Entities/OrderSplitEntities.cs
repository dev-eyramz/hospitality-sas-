namespace HospitalitySaaS.Domain.Entities;

public enum SplitPaymentStatus { Unpaid, Paid, Refunded }

/// <summary>
/// A sub-check of an Order — see 041_order_splits.sql for why this is
/// a financially independent row (its own Subtotal/Tax/Total/
/// PaymentStatus) rather than a computed view over the parent order's
/// line items. An order with splits keeps its own Subtotal/Tax/Total
/// as the whole-order figures throughout — those never get divided up
/// or zeroed once split; the splits are an additional, parallel
/// breakdown for payment purposes, not a replacement of the order's
/// own totals.
/// </summary>
public class OrderSplit : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrderId { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal TipAmount { get; set; }
    public decimal Total { get; set; }
    public SplitPaymentStatus PaymentStatus { get; set; } = SplitPaymentStatus.Unpaid;
    public DateTimeOffset CreatedAt { get; set; }

    public Order? Order { get; set; }
    public ICollection<OrderSplitLineAllocation> LineAllocations { get; set; } = new List<OrderSplitLineAllocation>();
}

/// <summary>
/// Only populated for an itemized split — see OrderSplit's doc
/// comment. QuantityAllocated is a portion of one OrderLineItem's
/// Quantity, not a separate line item of its own: two guests splitting
/// one shared appetizer that was ordered as Quantity=1 is NOT
/// representable here (you can't allocate a fraction of 1 unit) — that
/// case has to be handled as an even split, or the appetizer ordered
/// as its own line with Quantity=2 in the first place.
/// </summary>
public class OrderSplitLineAllocation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrderSplitId { get; set; }
    public Guid OrderLineItemId { get; set; }
    public int QuantityAllocated { get; set; }

    public OrderSplit? OrderSplit { get; set; }
    public OrderLineItem? OrderLineItem { get; set; }
}

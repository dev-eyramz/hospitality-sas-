namespace HospitalitySaaS.Domain.Entities;

// =====================================================================
// Inventory
// =====================================================================

public enum StockUnit { Each, G, Kg, Ml, L, Oz, Lb }

public class InventoryItem : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Sku { get; set; }
    public StockUnit Unit { get; set; }
    public decimal CurrentQuantity { get; set; }
    public decimal ReorderThreshold { get; set; }
    public decimal? UnitCost { get; set; }
    public Guid? InventoryCategoryId { get; set; }
    public Guid? PreferredSupplierId { get; set; }
    public decimal? ParLevel { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
}

public class InventoryCount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Status { get; set; } = "Draft";
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public ICollection<InventoryCountLine> Lines { get; set; } = new List<InventoryCountLine>();
}

public class InventoryCountLine : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InventoryCountId { get; set; }
    public Guid InventoryItemId { get; set; }
    public decimal SystemQuantity { get; set; }
    public decimal CountedQuantity { get; set; }
    public bool IsCounted { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class InventoryCategory : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public class MenuCategory : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum StockMovementType { Received, Sold, Wasted, Adjusted }

/// <summary>
/// Append-only ledger of every inventory change. InventoryItem.CurrentQuantity
/// is the live/materialized counter used for fast reads; this table is
/// the audit trail of how it got there — same pattern as audit_logs,
/// but domain-specific (tied to a reference order, has a signed delta).
/// </summary>
public class StockMovement : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InventoryItemId { get; set; }
    public StockMovementType MovementType { get; set; }
    public decimal QuantityDelta { get; set; }   // positive = added, negative = consumed
    public Guid? ReferenceOrderId { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public InventoryItem? InventoryItem { get; set; }
}

// =====================================================================
// Menu & recipes
// =====================================================================

public class MenuItem : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Sku { get; set; }
    public string? Description { get; set; }
    public string? Category { get; set; }
    public Guid? MenuCategoryId { get; set; }
    public decimal Price { get; set; }
    public bool IsAvailable { get; set; } = true;  // manual 86 override, independent of stock
    public bool IsActive { get; set; } = true;
    public Guid? KitchenStationId { get; set; }    // which station preps this — see 020_kitchen_stations.sql
    public string? PhotoUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
    public ICollection<MenuItemIngredient> Ingredients { get; set; } = new List<MenuItemIngredient>();
}

/// <summary>
/// The recipe / bill-of-materials line: how much of one inventory item
/// one unit of this menu item consumes.
/// </summary>
public class MenuItemIngredient : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid MenuItemId { get; set; }
    public Guid InventoryItemId { get; set; }
    public decimal QuantityRequired { get; set; }

    public MenuItem? MenuItem { get; set; }
    public InventoryItem? InventoryItem { get; set; }
}

// =====================================================================
// Dining tables (dine-in only)
// =====================================================================

public enum TableStatus { Available, Occupied, Reserved }

public class DiningTable : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Label { get; set; } = string.Empty;
    public int SeatCapacity { get; set; }
    public TableStatus Status { get; set; } = TableStatus.Available;
    public bool IsActive { get; set; } = true;
    public Guid? SectionId { get; set; }
    public decimal? PosX { get; set; }
    public decimal? PosY { get; set; }
    public string? PhotoUrl { get; set; }

    public Venue? Venue { get; set; }
}

public class DiningSection : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public class ServerSectionAssignment : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DiningSectionId { get; set; }
    public Guid StaffMemberId { get; set; }
    public DateOnly AssignedDate { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class TableCombination : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }
}

/// <summary>Pure join table — see migration's doc comment on why it has no TenantId/RLS of its own.</summary>
public class TableCombinationMember
{
    public Guid TableCombinationId { get; set; }
    public Guid DiningTableId { get; set; }
}

public enum PromotionDiscountType { Percent, Fixed }

public class Promotion : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string? Description { get; set; }
    public PromotionDiscountType DiscountType { get; set; }
    public decimal DiscountValue { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public int? MaxRedemptions { get; set; }
    public int RedemptionCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class PromotionRedemption : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PromotionId { get; set; }
    public Guid OrderId { get; set; }
    public decimal DiscountAmount { get; set; }
    public DateTimeOffset RedeemedAt { get; set; }
}

// =====================================================================
// Orders
// =====================================================================

public enum FulfillmentType { DineIn, Pickup, Delivery }
public enum OrderChannel { InPerson, Online }

public enum OrderStatus { Placed, Confirmed, Preparing, Ready, OutForDelivery, Completed, Cancelled }

public enum PaymentStatus { Unpaid, Paid, Refunded }

public class Order : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public DateOnly OrderDate { get; set; }        // day bucket used for order numbering — see 019_orders.sql
    public int OrderNumber { get; set; }           // per (venue_id, order_date), NOT globally unique

    public FulfillmentType FulfillmentType { get; set; }
    public OrderChannel Channel { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Placed;

    public Guid? DiningTableId { get; set; }        // set when FulfillmentType == DineIn
    public Guid? CustomerAccountId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }

    // Structured delivery address — see 019_orders.sql for why not one
    // free-text field. Latitude/longitude are nullable and populated
    // by a future geocoding integration, not by this backend.
    public string? DeliveryStreet { get; set; }
    public string? DeliveryCity { get; set; }
    public string? DeliveryRegion { get; set; }
    public string? DeliveryPostalCode { get; set; }
    public string? DeliveryCountry { get; set; }
    public string? DeliveryNotes { get; set; }
    public decimal? DeliveryLatitude { get; set; }
    public decimal? DeliveryLongitude { get; set; }

    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal TipAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public string? DiscountReason { get; set; }
    public Guid? CompedByStaffId { get; set; }
    public DateTimeOffset? CompedAt { get; set; }
    public string? Notes { get; set; }
    public decimal Total { get; set; }
    public Guid? ServedByStaffMemberId { get; set; }
    public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Unpaid;
    public string? PaymentMethod { get; set; }
    public string? ExternalChannel { get; set; }
    public string? ExternalOrderId { get; set; }

    public DateTimeOffset PlacedAt { get; set; }
    public DateTimeOffset? ReadyAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancellationReason { get; set; }

    public Venue? Venue { get; set; }
    public DiningTable? DiningTable { get; set; }
    public ICollection<OrderLineItem> LineItems { get; set; } = new List<OrderLineItem>();
}

public class OrderLineItem : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrderId { get; set; }
    public Guid MenuItemId { get; set; }
    public string MenuItemNameSnapshot { get; set; } = string.Empty; // menu items change over time; the order should show what was actually ordered
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }           // snapshot at time of order — price changes shouldn't rewrite history
    public decimal LineTotal { get; set; }
    public decimal TaxAmount { get; set; }           // this line's share of order.Tax — see 039_order_mutation_support.sql (renumbered on this branch — see that migration's header note)
    public string? RecipeSnapshot { get; set; }
    public bool IsVoided { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
    public string? Notes { get; set; }

    public MenuItem? MenuItem { get; set; }
}

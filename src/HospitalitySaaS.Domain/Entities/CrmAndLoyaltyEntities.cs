namespace HospitalitySaaS.Domain.Entities;

// =====================================================================
// Customer profiles (CRM)
// =====================================================================

public class Customer : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public bool EmailMarketingOptIn { get; set; }
    public DateTimeOffset? EmailMarketingConsentAt { get; set; }
    public string? EmailMarketingConsentSource { get; set; }
    public bool SmsMarketingOptIn { get; set; }
    public DateTimeOffset? SmsMarketingConsentAt { get; set; }
    public string? SmsMarketingConsentSource { get; set; }
    public string? Tags { get; set; }              // comma-separated: "VIP,Regular,Birthday-Club"
    public decimal LifetimeValue { get; set; }     // rolling sum of completed order totals
    public int VisitCount { get; set; }            // rolling count of completed orders
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<CustomerFeedback> Feedback { get; set; } = new List<CustomerFeedback>();
}

public class CustomerFeedback : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid? OrderId { get; set; }
    public int Rating { get; set; }               // 1-5
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Customer? Customer { get; set; }
    public Order? Order { get; set; }
}

// =====================================================================
// Loyalty programs
// =====================================================================

public class LoyaltyProgram : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public decimal PointsPerDollar { get; set; } = 1m;   // earn rate
    public int PointsPerReward { get; set; } = 100;       // how many points = one reward
    public decimal RewardAmount { get; set; } = 5m;        // dollar value of one reward
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
    public ICollection<LoyaltyAccount> Accounts { get; set; } = new List<LoyaltyAccount>();
}

public class LoyaltyAccount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid LoyaltyProgramId { get; set; }
    public Guid CustomerId { get; set; }
    public int PointsBalance { get; set; }
    public int LifetimePointsEarned { get; set; }
    public int LifetimePointsRedeemed { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public LoyaltyProgram? LoyaltyProgram { get; set; }
    public Customer? Customer { get; set; }
    public ICollection<LoyaltyTransaction> Transactions { get; set; } = new List<LoyaltyTransaction>();
}

public enum LoyaltyTransactionType { Earned, Redeemed, Adjusted, Expired }

public class LoyaltyTransaction : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid LoyaltyAccountId { get; set; }
    public LoyaltyTransactionType Type { get; set; }
    public int Points { get; set; }                // positive = earned, negative = redeemed/expired
    public Guid? ReferenceOrderId { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public LoyaltyAccount? LoyaltyAccount { get; set; }
}

// =====================================================================
// Gift cards
// =====================================================================

public enum GiftCardStatus { Active, Depleted, Voided }

public class GiftCard : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Code { get; set; } = string.Empty;       // redemption code (unique per tenant)
    public decimal OriginalAmount { get; set; }
    public decimal CurrentBalance { get; set; }
    public GiftCardStatus Status { get; set; } = GiftCardStatus.Active;
    public string? PurchaserName { get; set; }
    public string? PurchaserEmail { get; set; }
    public string? RecipientName { get; set; }
    public string? RecipientEmail { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
    public ICollection<GiftCardTransaction> Transactions { get; set; } = new List<GiftCardTransaction>();
}

public enum GiftCardTransactionType { Purchase, Redemption, Refund, Adjustment }

public class GiftCardTransaction : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid GiftCardId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public string? PaymentMethod { get; set; }
    public GiftCardTransactionType Type { get; set; }
    public decimal Amount { get; set; }             // positive = load/refund, negative = redemption
    public decimal BalanceAfter { get; set; }
    public Guid? ReferenceOrderId { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public GiftCard? GiftCard { get; set; }
}

// =====================================================================
// Supplier management
// =====================================================================

public class Supplier : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ContactName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<PurchaseOrder> PurchaseOrders { get; set; } = new List<PurchaseOrder>();
}

public enum PurchaseOrderStatus { Draft, Submitted, Received, Cancelled }

public class PurchaseOrder : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid SupplierId { get; set; }
    public PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Draft;
    public decimal TotalCost { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset ExpectedDeliveryDate { get; set; }
    public DateTimeOffset? ReceivedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
    public Supplier? Supplier { get; set; }
    public ICollection<PurchaseOrderLine> Lines { get; set; } = new List<PurchaseOrderLine>();
}

public class PurchaseOrderLine : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public Guid InventoryItemId { get; set; }
    public decimal QuantityOrdered { get; set; }
    public decimal QuantityReceived { get; set; }
    public decimal UnitCost { get; set; }
    public decimal LineTotal { get; set; }

    public PurchaseOrder? PurchaseOrder { get; set; }
    public InventoryItem? InventoryItem { get; set; }
}

// =====================================================================
// Delivery tracking
// =====================================================================

public enum DeliveryStatus { Pending, Assigned, InTransit, Delivered, Failed }

public class Delivery : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrderId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? AssignedDriverId { get; set; }        // staff member who is delivering
    public Guid? AssignedRiderId { get; set; }
    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;
    public string? DeliveryAddress { get; set; }
    public decimal? DeliveryLatitude { get; set; }
    public decimal? DeliveryLongitude { get; set; }
    public decimal? RiderLatitude { get; set; }
    public decimal? RiderLongitude { get; set; }
    public DateTimeOffset? RiderLocationUpdatedAt { get; set; }
    public string? DriverNotes { get; set; }
    public DateTimeOffset? AssignedAt { get; set; }
    public DateTimeOffset? DepartedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Order? Order { get; set; }
    public StaffMember? AssignedDriver { get; set; }
    public DeliveryRiderAccount? AssignedRider { get; set; }
    public Venue? Venue { get; set; }
}

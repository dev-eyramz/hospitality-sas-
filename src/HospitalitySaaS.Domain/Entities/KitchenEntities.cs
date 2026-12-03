namespace HospitalitySaaS.Domain.Entities;

public class KitchenStation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public int WarningThresholdMinutes { get; set; }
    public int LateThresholdMinutes { get; set; }
    public bool IsActive { get; set; } = true;

    public Venue? Venue { get; set; }
}

public enum KitchenTicketStatus { New, InProgress, Ready, Bumped, Voided }

/// <summary>
/// One station's slice of one order. An order with items spanning
/// three stations produces three tickets. See KitchenTicketService for
/// how tickets are generated and how an order's own status advances
/// once all of its tickets are done.
/// </summary>
public class KitchenTicket : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrderId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? StationId { get; set; }   // null = unrouted (menu item had no station assigned)
    public KitchenTicketStatus Status { get; set; } = KitchenTicketStatus.New;

    public DateTimeOffset FiredAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? ReadyAt { get; set; }
    public DateTimeOffset? BumpedAt { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
    public bool IsAmended { get; set; }
    public DateTimeOffset? LastAmendedAt { get; set; }

    public Order? Order { get; set; }
    public KitchenStation? Station { get; set; }
    public ICollection<KitchenTicketLineItem> LineItems { get; set; } = new List<KitchenTicketLineItem>();
}

public class KitchenTicketLineItem : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TicketId { get; set; }
    public Guid OrderLineItemId { get; set; }
    public bool IsVoided { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }

    public KitchenTicket? Ticket { get; set; }
    public OrderLineItem? OrderLineItem { get; set; }
}

public class KitchenProductionEntry : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public DateOnly ProductionDate { get; set; }
    public Guid MenuItemId { get; set; }
    public int PlannedQuantity { get; set; }
    public int CookedQuantity { get; set; }
    public int ReadyQuantity { get; set; }
    public int ServedQuantity { get; set; }
    public int LeftoverQuantity { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public string? Notes { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public MenuItem? MenuItem { get; set; }
}

public class KitchenManualTicket : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? StationId { get; set; }
    public Guid? MenuItemId { get; set; }
    public string Title { get; set; } = string.Empty;
    public int Quantity { get; set; } = 1;
    public string? Instructions { get; set; }
    public KitchenTicketStatus Status { get; set; } = KitchenTicketStatus.New;
    public DateTimeOffset? DueAt { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? ReadyAt { get; set; }
    public DateTimeOffset? BumpedAt { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidReason { get; set; }

    public KitchenStation? Station { get; set; }
    public MenuItem? MenuItem { get; set; }
}

public class KitchenTeamMessage : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? TicketId { get; set; }
    public Guid? OrderId { get; set; }
    public Guid? ManualTicketId { get; set; }
    public Guid? AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }

    public KitchenTicket? Ticket { get; set; }
    public Order? Order { get; set; }
    public KitchenManualTicket? ManualTicket { get; set; }
}

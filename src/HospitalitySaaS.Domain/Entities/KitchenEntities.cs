namespace HospitalitySaaS.Domain.Entities;

public class KitchenStation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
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

namespace HospitalitySaaS.Domain.Entities;

public enum RiderTenantLinkStatus { Pending, Approved, Rejected }

public class DeliveryRiderAccount
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public class DeliveryRiderTenantLink
{
    public Guid Id { get; set; }
    public Guid RiderAccountId { get; set; }
    public Guid TenantId { get; set; }
    public RiderTenantLinkStatus Status { get; set; } = RiderTenantLinkStatus.Pending;
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedByUserAccountId { get; set; }
}

public class DeliveryRiderNotification
{
    public Guid Id { get; set; }
    public Guid RiderAccountId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool IsRead { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

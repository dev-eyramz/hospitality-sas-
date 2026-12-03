using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace HospitalitySaaS.Application.Deliveries;

public record RiderTenantDirectoryItem(Guid Id, string Name, string Subdomain, IReadOnlyList<string> Venues);
public record RiderLinkDto(Guid Id, Guid TenantId, string TenantName, string Status, DateTimeOffset RequestedAt, DateTimeOffset? ReviewedAt);
public record RiderDeliveryDto(
    Guid Id,
    Guid TenantId,
    string TenantName,
    int OrderNumber,
    string Status,
    string? DeliveryAddress,
    decimal? DeliveryLatitude,
    decimal? DeliveryLongitude,
    decimal? RiderLatitude,
    decimal? RiderLongitude,
    DateTimeOffset? RiderLocationUpdatedAt,
    DateTimeOffset CreatedAt);
public record RiderNotificationDto(Guid Id, string Title, string Body, bool IsRead, DateTimeOffset CreatedAt);
public record RiderDashboardDto(
    int Trips,
    int OrdersLoading,
    int OrdersFulfilled,
    int OrdersPending,
    IReadOnlyList<RiderLinkDto> TenantLinks,
    IReadOnlyList<RiderDeliveryDto> Deliveries,
    IReadOnlyList<RiderNotificationDto> Notifications);
public record RiderAuthResult(bool Success, string? Error, Guid? RiderId, string? Token, DateTimeOffset? ExpiresAt);
public record RiderOperationResult(bool Success, string? Error, bool? EmailSent = null);
public record RiderTenantRequestDto(Guid Id, string RiderName, string Email, string Phone, DateTimeOffset RequestedAt);
public record ApprovedRiderDto(Guid Id, string Name, string Email, string Phone);

public class DeliveryRiderService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IConfiguration _configuration;
    private readonly IEmailSenderFactory _emailSenderFactory;
    private readonly ILogger<DeliveryRiderService> _logger;

    public DeliveryRiderService(
        AppDbContext db,
        ITenantContext tenantContext,
        IConfiguration configuration,
        IEmailSenderFactory emailSenderFactory,
        ILogger<DeliveryRiderService> logger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _configuration = configuration;
        _emailSenderFactory = emailSenderFactory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<RiderTenantDirectoryItem>> GetActiveTenantsAsync(CancellationToken ct)
    {
        var tenants = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Status == "active")
            .OrderBy(tenant => tenant.Name)
            .Select(tenant => new { tenant.Id, tenant.Name, tenant.Subdomain })
            .ToListAsync(ct);

        var result = new List<RiderTenantDirectoryItem>(tenants.Count);
        foreach (var tenant in tenants)
        {
            _tenantContext.Set(tenant.Id, tenant.Subdomain);
            var venues = await _db.Venues.AsNoTracking()
                .Where(venue => venue.TenantId == tenant.Id && venue.IsActive)
                .OrderBy(venue => venue.Name)
                .Select(venue => venue.Name)
                .ToListAsync(ct);
            result.Add(new RiderTenantDirectoryItem(tenant.Id, tenant.Name, tenant.Subdomain, venues));
        }

        return result;
    }

    public async Task<RiderAuthResult> RegisterAsync(
        string email,
        string password,
        string firstName,
        string lastName,
        string phone,
        IReadOnlyCollection<Guid> tenantIds,
        CancellationToken ct)
    {
        email = email.Trim().ToLowerInvariant();
        firstName = firstName.Trim();
        lastName = lastName.Trim();
        phone = phone.Trim();

        if (email.Length == 0 || firstName.Length == 0 || lastName.Length == 0 || phone.Length == 0)
            return new RiderAuthResult(false, "Name, email, and phone are required.", null, null, null);
        if (password.Length < 10)
            return new RiderAuthResult(false, "Password must be at least 10 characters.", null, null, null);
        if (tenantIds.Count == 0 || tenantIds.Count > 20 || tenantIds.Distinct().Count() != tenantIds.Count)
            return new RiderAuthResult(false, "Select between 1 and 20 unique tenants.", null, null, null);

        if (await _db.DeliveryRiderAccounts.AnyAsync(account => account.Email == email, ct))
            return new RiderAuthResult(false, "An account with this email already exists.", null, null, null);

        var activeTenantIds = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Status == "active" && tenantIds.Contains(tenant.Id))
            .Select(tenant => tenant.Id)
            .ToListAsync(ct);
        if (activeTenantIds.Count != tenantIds.Count)
            return new RiderAuthResult(false, "One or more selected tenants are no longer available.", null, null, null);

        var now = DateTimeOffset.UtcNow;
        var rider = new DeliveryRiderAccount
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            FirstName = firstName,
            LastName = lastName,
            Phone = phone,
            CreatedAt = now
        };
        _db.DeliveryRiderAccounts.Add(rider);

        foreach (var tenantId in activeTenantIds)
        {
            _db.DeliveryRiderTenantLinks.Add(new DeliveryRiderTenantLink
            {
                Id = Guid.NewGuid(),
                RiderAccountId = rider.Id,
                TenantId = tenantId,
                Status = RiderTenantLinkStatus.Pending,
                RequestedAt = now
            });
            _db.DeliveryRiderNotifications.Add(new DeliveryRiderNotification
            {
                Id = Guid.NewGuid(),
                RiderAccountId = rider.Id,
                Title = "Application submitted",
                Body = "Your delivery-partner application is waiting for the selected tenant to review it.",
                CreatedAt = now
            });
        }

        await _db.SaveChangesAsync(ct);
        var (token, expiresAt) = IssueAccessToken(rider);
        return new RiderAuthResult(true, null, rider.Id, token, expiresAt);
    }

    public async Task<RiderAuthResult> LoginAsync(string email, string password, CancellationToken ct)
    {
        email = email.Trim().ToLowerInvariant();
        var rider = await _db.DeliveryRiderAccounts
            .FirstOrDefaultAsync(account => account.Email == email && account.IsActive, ct);
        if (rider is null || !BCrypt.Net.BCrypt.Verify(password, rider.PasswordHash))
            return new RiderAuthResult(false, "Email or password is incorrect.", null, null, null);

        var (token, expiresAt) = IssueAccessToken(rider);
        return new RiderAuthResult(true, null, rider.Id, token, expiresAt);
    }

    public async Task<RiderDashboardDto> GetDashboardAsync(Guid riderId, CancellationToken ct)
    {
        var rider = await _db.DeliveryRiderAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == riderId && account.IsActive, ct);
        if (rider is null)
            throw new InvalidOperationException("Rider account is unavailable.");

        var links = await _db.DeliveryRiderTenantLinks.AsNoTracking()
            .Where(link => link.RiderAccountId == riderId)
            .OrderByDescending(link => link.RequestedAt)
            .ToListAsync(ct);
        var tenantIds = links.Select(link => link.TenantId).Distinct().ToArray();
        var tenants = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenantIds.Contains(tenant.Id))
            .ToDictionaryAsync(tenant => tenant.Id, ct);

        var linkDtos = links
            .Where(link => tenants.ContainsKey(link.TenantId))
            .Select(link => new RiderLinkDto(
                link.Id,
                link.TenantId,
                tenants[link.TenantId].Name,
                link.Status.ToString(),
                link.RequestedAt,
                link.ReviewedAt))
            .ToList();

        var deliveries = new List<RiderDeliveryDto>();
        var trips = 0;
        var loading = 0;
        var fulfilled = 0;
        var pending = 0;

        foreach (var link in links.Where(link =>
                     link.Status == RiderTenantLinkStatus.Approved
                     && tenants.TryGetValue(link.TenantId, out var tenant)
                     && tenant.Status == "active"))
        {
            var tenant = tenants[link.TenantId];
            _tenantContext.Set(tenant.Id, tenant.Subdomain);

            var tenantDeliveries = _db.Deliveries.AsNoTracking()
                .Where(delivery => delivery.TenantId == tenant.Id
                    && (delivery.AssignedRiderId == riderId
                        || (delivery.Status == DeliveryStatus.Pending
                            && delivery.AssignedRiderId == null
                            && delivery.AssignedDriverId == null
                            && (delivery.Order!.Status == OrderStatus.Ready
                                || delivery.Order.Status == OrderStatus.OutForDelivery))));

            trips += await _db.Deliveries.AsNoTracking()
                .CountAsync(delivery => delivery.TenantId == tenant.Id && delivery.AssignedRiderId == riderId, ct);
            loading += await tenantDeliveries.CountAsync(
                delivery => delivery.AssignedRiderId == riderId && delivery.Status == DeliveryStatus.InTransit, ct);
            fulfilled += await tenantDeliveries.CountAsync(
                delivery => delivery.AssignedRiderId == riderId && delivery.Status == DeliveryStatus.Delivered, ct);
            pending += await tenantDeliveries.CountAsync(
                delivery => (delivery.AssignedRiderId == riderId && delivery.Status == DeliveryStatus.Assigned)
                    || (delivery.Status == DeliveryStatus.Pending && delivery.AssignedRiderId == null
                        && delivery.AssignedDriverId == null
                        && (delivery.Order!.Status == OrderStatus.Ready
                            || delivery.Order.Status == OrderStatus.OutForDelivery)), ct);

            var recent = await tenantDeliveries
                .Include(delivery => delivery.Order)
                .OrderByDescending(delivery => delivery.CreatedAt)
                .Take(30)
                .Select(delivery => new RiderDeliveryDto(
                    delivery.Id,
                    tenant.Id,
                    tenant.Name,
                    delivery.Order!.OrderNumber,
                    delivery.Status.ToString(),
                    delivery.AssignedRiderId == riderId ? delivery.DeliveryAddress : null,
                    delivery.AssignedRiderId == riderId ? delivery.DeliveryLatitude : null,
                    delivery.AssignedRiderId == riderId ? delivery.DeliveryLongitude : null,
                    delivery.AssignedRiderId == riderId && delivery.Status == DeliveryStatus.InTransit ? delivery.RiderLatitude : null,
                    delivery.AssignedRiderId == riderId && delivery.Status == DeliveryStatus.InTransit ? delivery.RiderLongitude : null,
                    delivery.AssignedRiderId == riderId && delivery.Status == DeliveryStatus.InTransit ? delivery.RiderLocationUpdatedAt : null,
                    delivery.CreatedAt))
                .ToListAsync(ct);
            deliveries.AddRange(recent);
        }

        var notifications = await _db.DeliveryRiderNotifications.AsNoTracking()
            .Where(notification => notification.RiderAccountId == riderId)
            .OrderByDescending(notification => notification.CreatedAt)
            .Take(30)
            .Select(notification => new RiderNotificationDto(
                notification.Id, notification.Title, notification.Body, notification.IsRead, notification.CreatedAt))
            .ToListAsync(ct);

        return new RiderDashboardDto(
            trips,
            loading,
            fulfilled,
            pending,
            linkDtos,
            deliveries.OrderByDescending(delivery => delivery.CreatedAt).Take(100).ToList(),
            notifications);
    }

    public async Task<IReadOnlyList<RiderTenantRequestDto>> GetTenantRequestsAsync(Guid tenantId, CancellationToken ct)
    {
        var requests = await (
            from link in _db.DeliveryRiderTenantLinks.AsNoTracking()
            join rider in _db.DeliveryRiderAccounts.AsNoTracking() on link.RiderAccountId equals rider.Id
            where link.TenantId == tenantId && link.Status == RiderTenantLinkStatus.Pending
            orderby link.RequestedAt
            select new RiderTenantRequestDto(
                link.Id,
                rider.FirstName + " " + rider.LastName,
                rider.Email,
                rider.Phone,
                link.RequestedAt))
            .ToListAsync(ct);
        return requests;
    }

    public async Task<IReadOnlyList<ApprovedRiderDto>> GetApprovedRidersAsync(Guid tenantId, CancellationToken ct)
    {
        return await (
            from link in _db.DeliveryRiderTenantLinks.AsNoTracking()
            join rider in _db.DeliveryRiderAccounts.AsNoTracking() on link.RiderAccountId equals rider.Id
            where link.TenantId == tenantId
                && link.Status == RiderTenantLinkStatus.Approved
                && rider.IsActive
            orderby rider.FirstName, rider.LastName
            select new ApprovedRiderDto(
                rider.Id,
                rider.FirstName + " " + rider.LastName,
                rider.Email,
                rider.Phone))
            .ToListAsync(ct);
    }

    public async Task<RiderOperationResult> ReviewTenantLinkAsync(
        Guid tenantId,
        Guid linkId,
        Guid reviewerId,
        bool approve,
        CancellationToken ct)
    {
        var link = await _db.DeliveryRiderTenantLinks
            .FirstOrDefaultAsync(candidate => candidate.Id == linkId
                && candidate.TenantId == tenantId
                && candidate.Status == RiderTenantLinkStatus.Pending, ct);
        if (link is null)
            return new RiderOperationResult(false, "Pending rider request not found.");

        var rider = await _db.DeliveryRiderAccounts
            .FirstOrDefaultAsync(account => account.Id == link.RiderAccountId && account.IsActive, ct);
        if (rider is null)
            return new RiderOperationResult(false, "Rider account is unavailable.");

        var tenant = await _db.Tenants.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == tenantId && candidate.Status == "active", ct);
        if (tenant is null)
            return new RiderOperationResult(false, "Tenant is no longer active.");

        var now = DateTimeOffset.UtcNow;
        link.Status = approve ? RiderTenantLinkStatus.Approved : RiderTenantLinkStatus.Rejected;
        link.ReviewedAt = now;
        link.ReviewedByUserAccountId = reviewerId;
        var decision = approve ? "approved" : "declined";
        var body = approve
            ? $"Your delivery-partner application for {tenant.Name} was approved."
            : $"Your delivery-partner application for {tenant.Name} was declined.";
        _db.DeliveryRiderNotifications.Add(new DeliveryRiderNotification
        {
            Id = Guid.NewGuid(),
            RiderAccountId = rider.Id,
            Title = $"Application {decision}",
            Body = body,
            CreatedAt = now
        });
        await _db.SaveChangesAsync(ct);

        if (!approve)
            return new RiderOperationResult(true, null, false);

        var sender = await _emailSenderFactory.GetSenderAsync(ct);
        var emailResult = await sender.SendAsync(rider.Email, $"Application {decision}", body, ct);
        if (!emailResult.Success)
        {
            _logger.LogWarning(
                "Could not send rider application email for rider {RiderId} in tenant {TenantId}: {EmailError}",
                rider.Id, tenantId, emailResult.Error);
        }

        return new RiderOperationResult(true, emailResult.Error, emailResult.Success);
    }

    public async Task<RiderOperationResult> AssignRiderAsync(
        Guid tenantId,
        Guid deliveryId,
        Guid riderId,
        CancellationToken ct)
    {
        if (!await IsApprovedLinkAsync(tenantId, riderId, ct))
            return new RiderOperationResult(false, "Rider is not approved for this tenant.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var updated = await _db.Deliveries
            .Where(delivery => delivery.Id == deliveryId
                && delivery.TenantId == tenantId
                && delivery.Status == DeliveryStatus.Pending
                && delivery.AssignedDriverId == null
                && delivery.AssignedRiderId == null
                && (delivery.Order!.Status == OrderStatus.Ready
                    || delivery.Order.Status == OrderStatus.OutForDelivery))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.AssignedRiderId, riderId)
                .SetProperty(delivery => delivery.Status, DeliveryStatus.Assigned)
                .SetProperty(delivery => delivery.AssignedAt, now), ct);

        if (updated != 1)
            return new RiderOperationResult(false, "Delivery is not pending or has already been assigned.");

        var orderNumber = await _db.Deliveries.AsNoTracking()
            .Where(delivery => delivery.Id == deliveryId && delivery.TenantId == tenantId)
            .Select(delivery => delivery.Order!.OrderNumber)
            .SingleAsync(ct);
        var tenantName = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.Name)
            .SingleAsync(ct);

        _db.DeliveryRiderNotifications.Add(new DeliveryRiderNotification
        {
            Id = Guid.NewGuid(),
            RiderAccountId = riderId,
            Title = "Delivery assigned",
            Body = $"{tenantName} assigned you delivery for order #{orderNumber}.",
            CreatedAt = now
        });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new RiderOperationResult(true, null);
    }

    public async Task<RiderOperationResult> ClaimDeliveryAsync(
        Guid riderId,
        Guid tenantId,
        Guid deliveryId,
        CancellationToken ct)
    {
        if (!await IsApprovedLinkAsync(tenantId, riderId, ct))
            return new RiderOperationResult(false, "Rider is not approved for this tenant.");

        var tenant = await _db.Tenants.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == tenantId && candidate.Status == "active", ct);
        if (tenant is null)
            return new RiderOperationResult(false, "Tenant is no longer active.");

        _tenantContext.Set(tenant.Id, tenant.Subdomain);
        var now = DateTimeOffset.UtcNow;
        var updated = await _db.Deliveries
            .Where(delivery => delivery.Id == deliveryId
                && delivery.TenantId == tenantId
                && delivery.Status == DeliveryStatus.Pending
                && delivery.AssignedDriverId == null
                && delivery.AssignedRiderId == null
                && (delivery.Order!.Status == OrderStatus.Ready
                    || delivery.Order.Status == OrderStatus.OutForDelivery))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.AssignedRiderId, riderId)
                .SetProperty(delivery => delivery.Status, DeliveryStatus.Assigned)
                .SetProperty(delivery => delivery.AssignedAt, now), ct);

        if (updated != 1)
            return new RiderOperationResult(false, "Delivery is no longer available to claim.");

        _db.DeliveryRiderNotifications.Add(new DeliveryRiderNotification
        {
            Id = Guid.NewGuid(),
            RiderAccountId = riderId,
            Title = "Delivery claimed",
            Body = $"You claimed a delivery from {tenant.Name}.",
            CreatedAt = now
        });
        await _db.SaveChangesAsync(ct);
        return new RiderOperationResult(true, null);
    }

    public async Task<RiderOperationResult> UpdateDeliveryStatusAsync(
        Guid riderId,
        Guid tenantId,
        Guid deliveryId,
        DeliveryStatus newStatus,
        string? notes,
        CancellationToken ct)
    {
        if (!await IsApprovedLinkAsync(tenantId, riderId, ct))
            return new RiderOperationResult(false, "Rider is not approved for this tenant.");

        var tenant = await _db.Tenants.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == tenantId && candidate.Status == "active", ct);
        if (tenant is null)
            return new RiderOperationResult(false, "Tenant is no longer active.");

        _tenantContext.Set(tenant.Id, tenant.Subdomain);
        var delivery = await _db.Deliveries
            .FirstOrDefaultAsync(candidate => candidate.Id == deliveryId
                && candidate.TenantId == tenantId
                && candidate.AssignedRiderId == riderId, ct);
        if (delivery is null)
            return new RiderOperationResult(false, "Assigned delivery not found.");

        var validNextStatuses = delivery.Status switch
        {
            DeliveryStatus.Assigned => new[] { DeliveryStatus.InTransit, DeliveryStatus.Failed },
            DeliveryStatus.InTransit => new[] { DeliveryStatus.Delivered, DeliveryStatus.Failed },
            _ => Array.Empty<DeliveryStatus>()
        };
        if (!validNextStatuses.Contains(newStatus))
            return new RiderOperationResult(false, $"Cannot transition from {delivery.Status} to {newStatus}.");

        delivery.Status = newStatus;
        if (notes is not null) delivery.DriverNotes = notes;
        if (newStatus == DeliveryStatus.InTransit) delivery.DepartedAt = DateTimeOffset.UtcNow;
        if (newStatus == DeliveryStatus.Delivered) delivery.DeliveredAt = DateTimeOffset.UtcNow;
        if (newStatus is DeliveryStatus.Delivered or DeliveryStatus.Failed)
        {
            delivery.RiderLatitude = null;
            delivery.RiderLongitude = null;
            delivery.RiderLocationUpdatedAt = null;
        }
        if (newStatus is DeliveryStatus.InTransit or DeliveryStatus.Delivered)
        {
            var order = await _db.Orders.FirstOrDefaultAsync(candidate => candidate.Id == delivery.OrderId, ct);
            if (order is not null)
            {
                if (newStatus == DeliveryStatus.InTransit && order.Status == OrderStatus.Ready)
                    order.Status = OrderStatus.OutForDelivery;
                if (newStatus == DeliveryStatus.Delivered && order.Status is OrderStatus.Ready or OrderStatus.OutForDelivery)
                {
                    order.Status = OrderStatus.Completed;
                    order.CompletedAt = DateTimeOffset.UtcNow;
                }
            }
        }
        await _db.SaveChangesAsync(ct);
        return new RiderOperationResult(true, null);
    }

    public async Task<RiderOperationResult> RecordLocationAsync(
        Guid riderId,
        Guid tenantId,
        Guid deliveryId,
        decimal latitude,
        decimal longitude,
        CancellationToken ct)
    {
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
            return new RiderOperationResult(false, "Location coordinates are outside valid ranges.");

        if (!await IsApprovedLinkAsync(tenantId, riderId, ct))
            return new RiderOperationResult(false, "Rider is not approved for this tenant.");

        var tenant = await _db.Tenants.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == tenantId && candidate.Status == "active", ct);
        if (tenant is null)
            return new RiderOperationResult(false, "Tenant is no longer active.");

        _tenantContext.Set(tenant.Id, tenant.Subdomain);
        var now = DateTimeOffset.UtcNow;
        var updated = await _db.Deliveries
            .Where(delivery => delivery.Id == deliveryId
                && delivery.TenantId == tenantId
                && delivery.AssignedRiderId == riderId
                && delivery.Status == DeliveryStatus.InTransit
                && (delivery.RiderLocationUpdatedAt == null
                    || delivery.RiderLocationUpdatedAt <= now.AddSeconds(-10)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.RiderLatitude, latitude)
                .SetProperty(delivery => delivery.RiderLongitude, longitude)
                .SetProperty(delivery => delivery.RiderLocationUpdatedAt, now), ct);

        return updated == 1
            ? new RiderOperationResult(true, null)
            : new RiderOperationResult(false, "The delivery is not assigned to you, is no longer in transit, or was updated too recently.");
    }

    public async Task<bool> MarkNotificationReadAsync(Guid riderId, Guid notificationId, CancellationToken ct)
    {
        var notification = await _db.DeliveryRiderNotifications
            .FirstOrDefaultAsync(candidate => candidate.Id == notificationId
                && candidate.RiderAccountId == riderId, ct);
        if (notification is null) return false;
        if (!notification.IsRead)
        {
            notification.IsRead = true;
            await _db.SaveChangesAsync(ct);
        }
        return true;
    }

    public Task<bool> IsApprovedLinkAsync(Guid tenantId, Guid riderId, CancellationToken ct) =>
        (from link in _db.DeliveryRiderTenantLinks.AsNoTracking()
         join rider in _db.DeliveryRiderAccounts.AsNoTracking() on link.RiderAccountId equals rider.Id
         where link.TenantId == tenantId
             && link.RiderAccountId == riderId
             && link.Status == RiderTenantLinkStatus.Approved
             && rider.IsActive
         select link.Id).AnyAsync(ct);

    private (string Token, DateTimeOffset ExpiresAt) IssueAccessToken(DeliveryRiderAccount rider)
    {
        var signingKey = _configuration["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");
        var issuer = _configuration["Jwt:Issuer"] ?? "hospitality-saas";
        var audience = _configuration["Jwt:Audience"] ?? "hospitality-saas";
        var expiryMinutes = int.TryParse(_configuration["Jwt:ExpiryMinutes"], out var minutes) ? minutes : 60;
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(expiryMinutes);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, rider.Id.ToString()),
            new Claim(ClaimTypes.Email, rider.Email),
            new Claim(ClaimTypes.Role, "DeliveryRider"),
            new Claim("entity_type", "DeliveryRider"),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer, audience, claims,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);
        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}

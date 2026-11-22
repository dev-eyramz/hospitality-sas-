using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Realtime;

/// <summary>
/// Closes the audit's "WebSocket / real-time updates (Kitchen
/// display, order status push)" gap. Clients connect (with the SAME
/// JWT or API key used everywhere else — see the OnMessageReceived
/// customization in Program.cs for how a JWT gets here despite
/// browsers not letting a raw WebSocket handshake carry an
/// Authorization header), then call JoinVenue for each venue they
/// want live updates for (typically one — a KDS screen or an order
/// board is mounted at one venue).
///
/// GROUP ISOLATION IS THE SECURITY BOUNDARY HERE: a connection only
/// receives events for venues it explicitly joined, and JoinVenue
/// verifies the caller's own tenant_id claim owns that venue before
/// adding them to the group — see JoinVenue's body. Getting this
/// wrong would mean one tenant's kitchen display could show another
/// tenant's orders; treat any change to JoinVenue's verification with
/// the same care as a controller's tenant-scoping.
/// </summary>
[Authorize]
public class TenantEventsHub : Hub
{
    private readonly Infrastructure.Persistence.AppDbContext _db;

    public TenantEventsHub(Infrastructure.Persistence.AppDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Phase 2 addition: every authenticated connection is automatically
    /// placed into its own per-user group (no explicit Join call needed,
    /// unlike venues — a user always wants their own notifications, so
    /// there's no "which one" to ask). This is what lets
    /// UserNotificationRealtimeSender deliver an in-app notification the
    /// instant it's created to whichever of the user's devices/tabs are
    /// currently connected, while NotificationsController remains the
    /// source of truth for anyone not currently connected.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        var tenantIdClaim = Context.User?.FindFirst("tenant_id")?.Value;
        var userIdClaim = Context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (tenantIdClaim is not null && Guid.TryParse(tenantIdClaim, out var tenantId) &&
            userIdClaim is not null && Guid.TryParse(userIdClaim, out var userId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroupName(tenantId, userId));
        }

        await base.OnConnectedAsync();
    }

    public static string UserGroupName(Guid tenantId, Guid userAccountId) => $"tenant:{tenantId}:user:{userAccountId}";

    public async Task JoinVenue(Guid venueId)
    {
        var tenantIdClaim = Context.User?.FindFirst("tenant_id")?.Value;
        if (tenantIdClaim is null || !Guid.TryParse(tenantIdClaim, out var tenantId))
            throw new HubException("No tenant claim on this connection.");

        // AppDbContext's global query filter already restricts this to
        // the caller's own tenant (see ITenantContext — populated the
        // same way for a Hub invocation as an ordinary request, since
        // TenantResolutionMiddleware and AuthContextMiddleware both run
        // in the same pipeline a Hub connection goes through). This
        // query returning nothing for a venue that belongs to another
        // tenant IS the enforcement — not an extra check bolted on
        // after the fact.
        var venueExists = await _db.Set<Domain.Entities.Venue>().AsNoTracking()
            .AnyAsync(v => v.Id == venueId);
        if (!venueExists)
            throw new HubException("Venue not found, or does not belong to this tenant.");

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(tenantId, venueId));
    }

    public async Task LeaveVenue(Guid venueId)
    {
        var tenantIdClaim = Context.User?.FindFirst("tenant_id")?.Value;
        if (tenantIdClaim is null || !Guid.TryParse(tenantIdClaim, out var tenantId))
            return;

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(tenantId, venueId));
    }

    public static string GroupName(Guid tenantId, Guid venueId) => $"tenant:{tenantId}:venue:{venueId}";
}

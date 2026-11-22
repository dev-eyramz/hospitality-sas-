using System.Security.Claims;

namespace HospitalitySaaS.Api.Authorization;

/// <summary>
/// Closes an IDOR (broken object-level authorization) gap found during
/// the round-10 RBAC audit: several endpoints — clock-in, time-off
/// requests, shift-swap initiation/acceptance — accept a staffMemberId
/// directly in the request body/query with NOTHING checking that the
/// authenticated caller actually IS that staff member. A Staff-role
/// account could call these with an arbitrary staffMemberId and act as
/// someone else — clock a coworker in, request time off in their name,
/// accept a swap on their behalf.
///
/// The rule: Owner/Manager can act on behalf of ANY staff member
/// (legitimate — a manager correcting a forgotten clock-in, or
/// submitting time off for someone without app access). A Staff-role
/// caller can only act as the staff member linked to their OWN
/// account (via the staff_member_id claim set at login — see
/// AuthService.IssueToken). If a Staff-role account has no linked
/// staff record at all, they can't act as anyone.
/// </summary>
public static class StaffIdentityAuthorization
{
    public static bool CallerCanActAsStaffMember(ClaimsPrincipal user, Guid requestedStaffMemberId)
    {
        if (user.IsInRole("Owner") || user.IsInRole("Manager"))
            return true;

        var ownStaffMemberIdClaim = user.FindFirst("staff_member_id")?.Value;
        return ownStaffMemberIdClaim is not null
               && Guid.TryParse(ownStaffMemberIdClaim, out var ownId)
               && ownId == requestedStaffMemberId;
    }
}
